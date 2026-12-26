using System;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Core;

/// <summary>
/// AudioPipeline 的解码入队职责分部：解码包并把帧背压入采样队列。
/// 入队不持有解码锁；采样队列满时由本循环提交腾出空间后重试，不丢帧。
/// 字段与生命周期编排在主文件 AudioPipeline.cs。
/// </summary>
public sealed partial class AudioPipeline
{
    /// <summary>
    /// 解码单个包并把帧背压入采样队列。供 PipelineLoop 主解码与前瞻预解码共用；
    /// 解码在解码锁内完成（与 定位复位/Reset 互斥），入队与队列满时的提交腾位在锁外进行。
    /// </summary>
    /// <param name="packet">待解码的音频包。所有权归本方法：无论解码成功、取消还是暂停跳过，均由本方法负责 Dispose。</param>
    /// <param name="ct">本轮消费循环的令牌（循环入口固化）。用参数而不是现读 <see cref="_cts"/>，
    /// 否则旧循环在定位复位换掉 <see cref="_cts"/> 后会改用新令牌继续解码。</param>
    /// <param name="runId">本轮消费循环的运行代号（循环入口固化）。迟到帧归还与背压提交只对当轮生效。</param>
    private async Task DecodeAndEnqueueAsync(MediaPacket packet, CancellationToken ct, int runId)
    {
        // 包的所有权在本方法内转移：只要没能把包交给解码器，就必须由这里归还。
        // 等待锁期间循环被取消（定位复位取消令牌）时不会有任何一方接手该包，故显式归还。
        try
        {
            await _decodeLock.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            packet.Dispose();
            throw;
        }

        AudioFrame? decodedFrame;
        try
        {
            // 解码锁获取超时期间 定位复位 可能跳过 Reset，此处补做，确保解码器内部状态必然复位
            if (_pendingDecoderReset)
            {
                _decoder.Reset();
                _pendingDecoderReset = false;
            }

            // 解码锁超时期间定位复位可能跳过效果重置，此处补做，
            // 确保有状态效果（均衡器 biquad / 混响延迟线 / 压缩器包络）必然复位
            if (_pendingEffectReset)
            {
                _effectReset?.Invoke();
                _pendingEffectReset = false;
            }

            // 锁超时跳过的拉伸复位同样在解码锁内补做，避免与拉伸 Process 并发重建原生滤镜图。
            if (_pendingTimeStretchReset)
            {
                ResetTimeStretch();
                _pendingTimeStretchReset = false;
            }

            // 双重检查：获取锁后确认未暂停（防止在等待锁期间被 定位复位 暂停）
            if (_isPaused)
            {
                packet.Dispose();
                return; // finally 会释放锁
            }

            try
            {
                decodedFrame = await _decoder.DecodeAsync(packet);
            }
            finally
            {
                packet.Dispose();
            }
        }
        finally
        {
            _decodeLock.Release();
        }

        if (decodedFrame is null)
            return;

        // 入队移出解码锁：采样队列满时由本循环提交一小量子腾出空间后重试，不丢帧；
        // 等待空间期间定位复位无需等解码锁，不会被背压拖到 2s 超时后误走强清路径。
        while (true)
        {
            if (ct.IsCancellationRequested || Volatile.Read(ref _runId) != runId)
            {
                // 原生解码不可取消：返回时本轮可能已被定位复位作废（含解码锁超时强清队列路径），
                // 迟到帧不得写入新一轮采样队列，直接归还防池壳泄漏。
                ReturnFrame(decodedFrame);
                return;
            }

            if (_sampleQueue.TryEnqueue(decodedFrame))
                return;

            if (_sampleQueue.Count == 0)
            {
                // 空队列仍拒绝只可能是单帧本身超出字节上限等不可满足的配置；提交无法腾出空间，
                // 归还本帧避免无限重试（正常配置下空队列不会拒绝入队）。
                _logger.LogWarning(
                    "音频采样队列为空仍拒绝入队（帧 {Bytes} 字节，上限 {MaxBytes} 字节），本帧无法缓冲",
                    decodedFrame.Data.Length, _sampleQueue.MaxBytes);
                ReturnFrame(decodedFrame);
                return;
            }

            // 队列满（帧数/时长/字节任一上限）：先提交一小量子腾出空间再重试；音频不丢帧。
            try
            {
                if (!TrySubmitChunk(ct, runId))
                {
                    ReturnFrame(decodedFrame);
                    return;
                }
            }
            catch
            {
                ReturnFrame(decodedFrame);
                throw;
            }
        }
    }
}
