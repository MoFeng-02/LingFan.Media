using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using LingFan.Media.Outputs.Shared.Pcm;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Outputs.OpenSLES;

// OpenSlesOutput 的帧提交职责段（部分类，按职责拆分，编译期等价）。
// PCM 入队（背压/格式重协商/首帧锚点）与缓冲完成回调（回收/主时钟记账/节拍仪表）；
// 初始化与控制编排在主文件，播放器创建在 Player 段。
internal sealed unsafe partial class OpenSlesOutput
{
    /// <inheritdoc/>
    public void Submit(AudioFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ThrowIfSubmissionCanceled();
        // 惰性初始化（与 OpenAL/OHAudio 同契约）：解码器输出采样率/声道数可能首帧才回填，
        // OpenAsync 时刻未显式 Initialize；首个真实帧携带的参数即播放器创建参数。
        if (!_initialized)
        {
            if (_engineItf == IntPtr.Zero)
                throw new InvalidOperationException("OpenSL ES 输出尚未初始化，无法 Submit。");
            if (frame.SampleRate <= 0 || frame.Channels <= 0)
                throw new InvalidOperationException("OpenSL ES 输出尚未初始化，且音频帧未携带有效采样率/声道数。");
            Initialize(frame.SampleRate, frame.Channels);
        }
        if (!_initialized || _bqItf == IntPtr.Zero)
            throw new InvalidOperationException("OpenSL ES 输出尚未初始化，无法 Submit。");

        // 运行时格式重协商：帧采样率/声道数与当前播放器配置不一致时重建播放器。
        // MediaCodec 真实输出格式仅首帧 FORMAT_CHANGED 后可知（configure 初始值不可信），
        // 首帧到达即触发重建（HE-AAC v2 等场景 1ch->2ch、采样率翻倍）。
        if (frame.Channels != _channels || frame.SampleRate != _sampleRate)
        {
            if (frame.SampleRate <= 0 || frame.Channels <= 0)
                throw new ArgumentException($"音频帧采样率/声道数非法：{frame.SampleRate}Hz/{frame.Channels}ch。", nameof(frame));
            RecreatePlayer(frame.SampleRate, frame.Channels);
        }

        // 输出固定 S16：S16 直传；S32/F32 经 PcmS16 归一到 S16（租用缓冲，不接管帧所有权）。
        int byteLength = frame.FrameCount * frame.Channels * 2; // S16 目标字节数
        ReadOnlySpan<byte> pcm;
        byte[]? rented = null;
        if (frame.SampleFormat == SampleFormat.S16)
        {
            if (frame.Data.Length < byteLength)
                throw new ArgumentException($"音频帧数据不足：期望 {byteLength} 字节，实际 {frame.Data.Length} 字节。", nameof(frame));
            pcm = frame.Data.Span[..byteLength];
        }
        else
        {
            rented = ArrayPool<byte>.Shared.Rent(byteLength);
            Span<short> samples = MemoryMarshal.Cast<byte, short>(rented.AsSpan(0, byteLength));
            PcmS16.ConvertTo(frame.Data.Span, samples, frame.SampleFormat);
            pcm = rented.AsSpan(0, byteLength);
        }

        try
        {
            // 背压：按有限周期等待空闲缓冲，醒来先查暂停与释放状态再重试，避免暂停或设备停摆时无限阻塞。
            while (true)
            {
                ThrowIfSubmissionCanceled();
                if (_backpressure.Wait(BackpressurePollIntervalMs))
                    break;
            }

            lock (_gate)
            {
                try
                {
                    ThrowIfSubmissionCanceled();
                }
                catch
                {
                    _backpressure.Release();
                    throw;
                }

                // 取一个空闲原生缓冲（无则分配；池中缓冲容量不足时按新帧长重新分配并立即释放旧分配，
                // 否则按新帧长写入旧分配会造成原生堆越界写）
                NativeBuffer buffer;
                if (_freeBuffers.TryDequeue(out NativeBuffer pooled) && pooled.Capacity >= byteLength)
                {
                    buffer = pooled;
                }
                else
                {
                    if (pooled.Ptr != IntPtr.Zero) Marshal.FreeHGlobal(pooled.Ptr);
                    buffer = new NativeBuffer(Marshal.AllocHGlobal(byteLength), byteLength);
                }

                // 两个在途队列在 _gate 内成对入队，保证与完成回调、Flush 排空时的索引严格配对。
                _inFlightBuffers.Enqueue(buffer);
                _inFlightSamples.Enqueue(frame.FrameCount);
                try
                {
                    var dst = new Span<byte>((void*)buffer.Ptr, byteLength);
                    pcm.CopyTo(dst);

                    // 首帧锚点（一次性）：用首帧媒体 PTS 而非 0 作锚，使主时钟与实际可闻内容对齐。
                    Interlocked.CompareExchange(ref _anchorMediaTicks, frame.Timestamp.Ticks, long.MinValue);

                    var enqueue = GetVTable<SLResult_EnqueueDelegate>(_bqItf, SLOT_BQ_Enqueue);
                    int ret = enqueue(_bqItf, buffer.Ptr, (uint)byteLength);
                    if (ret != SL_RESULT_SUCCESS)
                        throw new InvalidOperationException($"BufferQueue Enqueue 失败，code={ret}。");
                }
                catch
                {
                    RollbackInFlight(buffer);
                    throw;
                }
            }
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>提交失败时回收刚入队的缓冲。</summary>
    /// <remarks>在途队列、背压与采样记账必须与完成回调及 Flush 互斥（两者都改这三者），
    /// 故整段在 <c>_gate</c> 内完成；缓冲已被 Flush/Dispose 排空时不得重复入池或归还背压。</remarks>
    /// <param name="target">待回收的缓冲。</param>
    private void RollbackInFlight(NativeBuffer target)
    {
        lock (_gate)
        {
            var buffers = new List<NativeBuffer>();
            var samples = new List<int>();
            while (_inFlightBuffers.TryDequeue(out var b)) buffers.Add(b);
            while (_inFlightSamples.TryDequeue(out int s)) samples.Add(s);

            int idx = buffers.FindLastIndex(b => b.Ptr == target.Ptr);
            if (idx >= 0)
            {
                buffers.RemoveAt(idx);
                if (idx < samples.Count) samples.RemoveAt(idx);
                _freeBuffers.Enqueue(target);
                _backpressure.Release();
            }

            foreach (var b in buffers) _inFlightBuffers.Enqueue(b);
            foreach (int s in samples) _inFlightSamples.Enqueue(s);
        }
    }

    private void OnBufferCompleted(IntPtr bq, IntPtr context)
    {
        // 本回调由 OpenSL ES 内部线程经反向 P/Invoke 调用：托管异常穿透原生栈会直接终止进程，
        // 故整个回调体必须兜底。
        try
        {
            // 一个缓冲播放完成：回收一个在途缓冲到空闲池，并释放背压信号。
            // 锁 _gate：重建窗口（STOPPED->清池->Destroy）内可能收到迟到回调；
            // TryDequeue 失败（池已被清空）则不 Release，防止信号量计数溢出（SemaphoreFullException）。
            lock (_gate)
            {
                if (_inFlightBuffers.TryDequeue(out NativeBuffer buffer))
                {
                    _freeBuffers.Enqueue(buffer);
                    _backpressure.Release();
                    // 主时钟记账：该缓冲的采样已实际播完（可闻）。同时记录步进时刻与缓冲时长，
                    // 供 GetPlaybackPosition 在两次步进之间做 1x 实时插值（消除阶梯量化）。
                    if (_inFlightSamples.TryDequeue(out int samples))
                    {
                        Interlocked.Add(ref _framesConsumed, samples);
                        long nowQpc = System.Diagnostics.Stopwatch.GetTimestamp();
                        Volatile.Write(ref _lastStepQpc, nowQpc);
                        _lastBufferSamples = samples;

                        // 节拍仪表：完成回调间隔 = 该缓冲实际播放时长（健康 约等于 capMs）+ 设备排空时间。
                        double capMs = samples * 1000.0 / _sampleRate;
                        int inFlightNow = _inFlightBuffers.Count;
                        if (inFlightNow < _paceInFlightMin) _paceInFlightMin = inFlightNow;
                        if (_pacePrevStepQpc != 0)
                        {
                            double intervalMs = System.Diagnostics.Stopwatch.GetElapsedTime(_pacePrevStepQpc, nowQpc).TotalMilliseconds;
                            _paceStepCount++;
                            _paceIntervalSumMs += intervalMs;
                            if (intervalMs > _paceIntervalPeakMs) _paceIntervalPeakMs = intervalMs;
                            // 真实欠载以「在途缓冲排空」为准：队列仍有缓冲时回调迟到只是调度抖动，
                            // 由在途缓冲吸收、不可闻；两者分开计数，否则抖动会被误报成欠载。
                            if (inFlightNow == 0)
                            {
                                _underrunCount++;
                                _underrunDebtMs += intervalMs - capMs;
                            }
                            else if (intervalMs > capMs * 1.25)
                            {
                                _callbackLateCount++;
                            }
                            if (_paceWindowStartQpc == 0)
                                _paceWindowStartQpc = nowQpc;
                            double windowSec = System.Diagnostics.Stopwatch.GetElapsedTime(_paceWindowStartQpc, nowQpc).TotalSeconds;
                            if (windowSec >= 5.0 && _paceStepCount >= 2)
                            {
                                double avg = _paceIntervalSumMs / _paceStepCount;
                                double debtRatio = _underrunDebtMs / (windowSec * 1000.0);
                                int minShown = _paceInFlightMin == int.MaxValue ? -1 : _paceInFlightMin;
                                _logger.LogInformation(
                                    "[OPENSLES-pace] 窗口={Sec:F1}s 欠载={Count} 次/累计 {Debt:F0} ms（占比 {Ratio:P0}）回调迟到={Late} 次 回调间隔均/峰={Avg:F1}/{Peak:F1} ms 在途最小={Min} 单缓冲={Cap:F1} ms",
                                    windowSec, _underrunCount, _underrunDebtMs, debtRatio, _callbackLateCount, avg, _paceIntervalPeakMs, minShown, capMs);
                                _paceWindowStartQpc = nowQpc;
                                _paceStepCount = 0; _paceIntervalSumMs = 0; _paceIntervalPeakMs = 0;
                                _underrunCount = 0; _underrunDebtMs = 0; _callbackLateCount = 0;
                                _paceInFlightMin = int.MaxValue;
                            }
                        }
                        _pacePrevStepQpc = nowQpc;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "OpenSL ES 缓冲完成回调异常");
        }
    }
}
