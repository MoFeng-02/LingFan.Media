using System;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Core;

/// <summary>
/// VideoPipeline 的解码生产者分部：独立解码循环（与呈现消费者分离），
/// 共享 _runId/_cts 会话状态，线程模型与主文件一致。字段与生命周期编排在主文件 VideoPipeline.cs。
/// </summary>
public sealed partial class VideoPipeline
{
    /// <summary>
    /// 解码生产者循环（独立于呈现消费者）。持续从包队列读取、解码、入队，将帧队列维持在
    /// <see cref="TargetDepth"/> 帧的前向缓冲；背压到位即让出，使呈现侧永远有帧可取，
    /// 从而把「解码延迟」与「呈现节拍」彻底解耦。
    /// </summary>
    private async Task DecodeLoop()
    {
        // 解码循环同样绑定运行代号：包通道被复位重建后，旧循环的收尾不得改动新一轮状态。
        int runId = Volatile.Read(ref _runId);
        // 本轮令牌在入口固化：定位复位会取消并换掉 _cts 实例，若每次都读字段，
        // 旧循环会改用新令牌继续存活并入队，取消就不再对它生效（与音频消费循环同口径）。
        CancellationToken ct = _cts.Token;
        try
        {
            // 解码生产者同样提升优先级，避免被 OS 调度抢占导致前向缓冲断供、呈现侧饿死。
            // 跨平台生效（Thread.Priority 为 BCL API），设置失败静默降级。
            try { System.Threading.Thread.CurrentThread.Priority = System.Threading.ThreadPriority.Highest; }
            catch { }
            while (!ct.IsCancellationRequested)
            {
                // 复位后旧轮作废：线程尚未退出也不得再从包通道取包。
                if (Volatile.Read(ref _runId) != runId)
                    break;

                // 解码循环心跳（冻结看门狗配套）：证明解码线程是否仍在循环。
                Interlocked.Exchange(ref _decodeHeartbeatQpc, System.Diagnostics.Stopwatch.GetTimestamp());
                _decodePhase = 0;

                if (_isPaused)
                {
                    await Task.Delay(10, ct);
                    continue;
                }

                // 背压：维持固定前向缓冲，避免无限超前占用内存；同时确保呈现侧永不被饿死。
                if (_frameQueue.Count >= TargetDepth)
                {
                    await Task.Delay(1, ct);
                    continue;
                }

                MediaPacket? packet;
                try
                {
                    _decodePhase = DecodePhaseReadPacket;
                    packet = await _packetQueue.Reader.ReadAsync(ct);
                }
                    catch (ChannelClosedException)
                    {
                        // 包通道在复位重建时会被替换：旧循环读到的「通道已关闭」是更换通道的结果，
                        // 不是流末。此时直接退场交给新一轮循环，避免把通道更换误判成播放完毕。
                        if (Volatile.Read(ref _runId) != runId)
                            break;

                        // EOS 意图已到达：提前置位，使下方 DRAIN 全窗口内 PipelineLoop 的
                        // Drop->Present 保护生效（否则 DRAIN 期间 eos 未置位，尾帧走真丢分支）。
                        _eosReached = true;
                        // 包源结束：必须先 DRAIN 解码器把末尾 B 帧重排缓冲（末段 GOP）全部取出入队，
                    // 再 Complete 帧队列 —— 顺序颠倒会让呈现侧提前收尾，末段 GOP 整批丢失。
                    // 只 Complete 不 DRAIN 时，H.264/H.265 尾部
                    // 重排帧会滞留 MFT 内部缓冲永不吐出，最后呈现帧因而冻结。
                    // 音频无 B 帧（无 ctts）不受影响，故仅视频侧需此 EOS 排空。
                    VideoFrame? drained = null;
                    try
                    {
                        while ((drained = await _decoder.FlushAsync()) != null)
                        {
                            // 排空期间定位复位可能已作废本轮：迟到帧不得写入新一轮队列。
                            if (Volatile.Read(ref _runId) != runId)
                            {
                                ReturnFrame(drained);
                                drained = null;
                                break;
                            }
                            await _frameQueue.EnqueueAsync(drained, ct);
                            drained = null; // 所有权已随入队转移
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException and not ChannelClosedException)
                    {
                        // 解码器排空失败是解码故障：不得以普通流末收尾（否则播放器误报 Ended）。
                        // 入队失败的那帧仍归本循环，归还防池壳泄漏。
                        if (drained != null) ReturnFrame(drained);
                        _logger.LogError(ex, "视频解码器 EOS 排空异常");
                        if (Volatile.Read(ref _runId) == runId && !_disposing)
                        {
                            _faulted = true;
                            _frameQueue.Complete();
                            Faulted?.Invoke(this, ex);
                        }
                        return;
                    }
                    catch (Exception ex)
                    {
                        // 取消或帧队列关闭属停止/复位路径：归还未入队帧并结束本轮。
                        if (drained != null) ReturnFrame(drained);
                        _logger.LogWarning(ex, "视频解码器 EOS 排空被取消或帧队列关闭（末段帧可能丢失）");
                    }
                    // Complete 前复查运行代号：复位后旧循环不得关闭新一轮的帧队列
                    // （否则新呈现循环会把「队空 + 已关闭」误判为流末而提前收尾）。
                    if (Volatile.Read(ref _runId) == runId)
                        _frameQueue.Complete();
                    break;
                }

                // 解码 + 后处理（加锁防止与 定位复位/Reset 竞态）
                _decodePhase = DecodePhaseLock;
                try
                {
                    await _decodeLock.WaitAsync(ct);
                }
                catch (OperationCanceledException)
                {
                    // 等锁期间被取消（定位复位会取消令牌，属常规路径）：包已取得但尚未交给解码器，
                    // 此处释放，否则 MediaPacket 持有的原生缓冲随每次定位泄漏。
                    // 锁未取得，因此不 Release（超发会让后续锁计数错乱）。
                    packet.Dispose();
                    throw;
                }
                VideoFrame? decodedFrame = null;
                try
                {
                    // 解码锁获取超时期间 定位复位 可能跳过 Reset，此处补做
                    if (_pendingDecoderReset)
                    {
                        _decoder.Reset();
                        _pendingDecoderReset = false;
                    }

                    // 解码锁超时期间 定位复位 可能跳过处理器重置，此处补做
                    if (_pendingProcessorReset)
                    {
                        _processorReset?.Invoke();
                        _pendingProcessorReset = false;
                    }

                    // 双重检查：获取锁后确认未暂停（防止在等待锁期间被 定位复位 暂停）
                    if (_isPaused)
                    {
                        packet.Dispose();
                        continue; // finally 会释放锁
                    }

                    try
                    {
                        _decodePhase = DecodePhaseDecode;
                        decodedFrame = await _decoder.DecodeAsync(packet);
                    }
                    finally
                    {
                        packet.Dispose();
                    }

                    if (decodedFrame != null && _processors != null)
                    {
                        // 经过视频后处理链（所有权转移）
                        foreach (var processor in _processors)
                        {
                            var input = decodedFrame;
                            try
                            {
                                decodedFrame = processor(input);
                            }
                            catch
                            {
                                // 处理器取得输入所有权后即使抛异常也不得遗留帧：兜底归还当前输入
                                //（VideoFrame.Dispose 与资源释放幂等，处理器已释放亦无害），
                                // 清空本地引用后由外层故障通道上报。
                                ReturnFrame(input);
                                decodedFrame = null;
                                throw;
                            }
                            if (decodedFrame == null)
                                break; // 处理器丢弃帧（已 Dispose 输入帧）
                        }
                    }
                }
                finally
                {
                    _decodeLock.Release();
                }

                // 解码返回后复查运行代号：原生解码不可取消，期间定位复位可能已重建队列与令牌
                // （含解码锁超时强清路径），迟到帧不得写入新一轮，归还防池壳泄漏并就此退场。
                if (Volatile.Read(ref _runId) != runId)
                {
                    if (decodedFrame != null) ReturnFrame(decodedFrame);
                    break;
                }

                // 入队在解码锁之外：避免持锁阻塞于满队列（与 定位复位 死锁）；
                // 满时 BoundedChannelFullMode.Wait 自动背压。
                if (decodedFrame != null)
                {
                    try
                    {
                        _decodePhase = DecodePhaseEnqueue;
                        await _frameQueue.EnqueueAsync(decodedFrame, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        ReturnFrame(decodedFrame);
                    }
                    catch (ChannelClosedException)
                    {
                        // 帧队列被收尾/停止关闭（时长收尾先关队列、后取消令牌）：入队失败是
                        // 正常退场而非解码故障——不走故障通道（否则自然收尾被误报 Error）。
                        // 帧所有权未随入队转移，归还防池壳泄漏。
                        ReturnFrame(decodedFrame);
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 正常退出（Stop 调用了 cts.Cancel）
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "视频解码生产者异常");
            // 故障 不等于 流末：不得让呈现循环把「队空 + decodeDone」误判为自然耗尽而假报播放完毕。
            // 标记故障并关闭帧队列（残留帧仍可排空呈现），由呈现循环收尾时上报 Faulted。
            // 释放进行中的异常不上报：释放竞态不得经 Faulted 污染播放器状态。
            if (Volatile.Read(ref _runId) == runId && !_disposing)
            {
                _faulted = true;
                _frameQueue.Complete();
                Faulted?.Invoke(this, ex);
            }
        }
        finally
        {
            // 只有当轮解码循环才能置这两个位：复位后旧循环退出时既不得让新一轮看起来已经解码完，
            // 也不得把新一轮的存活标志落下。
            if (Volatile.Read(ref _runId) == runId)
            {
                _decodeLoopAlive = false;
                _decodeDone = true;
            }
        }
    }
}
