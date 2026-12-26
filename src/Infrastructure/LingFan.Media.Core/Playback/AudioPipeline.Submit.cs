using System;
using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Core;

/// <summary>
/// AudioPipeline 的提交职责分部：采样提交与批提交。
/// 音频不丢帧（丢帧致声音断裂），提交后经 Synchronizer.OnAudioFrameSubmitted 更新主时钟。
/// 字段与生命周期编排在主文件 AudioPipeline.cs。
/// </summary>
public sealed partial class AudioPipeline
{
    /// <summary>
    /// 提交阶段单步：从采样队列出队至多一小量子（~<see cref="MaxSubmitChunkMs"/>）并提交。
    /// 管线主循环与解码前瞻阶段共用——前瞻解码中穿插提交，保证设备在途缓冲持续补货
    /// （消除"解码阶段零提交 -> 水库抽干 -> 欠载"窗口）。
    /// </summary>
    /// <returns>false = 已取消且队列已清空（调用方应退出循环）。</returns>
    /// <param name="ct">本轮消费循环的令牌（循环入口固化）。用参数而不是现读 <see cref="_cts"/>，
    /// 否则旧循环在定位复位换掉 <see cref="_cts"/> 后会改用新令牌继续提交。</param>
    /// <param name="runId">本轮消费循环的运行代号（循环入口固化）。取消清队前用它区分
    /// Stop/Dispose（仍属当轮，须归还残留帧）与定位复位（队列已属新一轮，不得抽干新采样）。</param>
    private bool TrySubmitChunk(CancellationToken ct, int runId)
    {
        // 关闭/停止：不再向渲染线程阻塞提交，直接归还剩余帧。
        // 避免 Stop/Dispose 时 SubmitBatch 卡在 WaitForBufferSpace 2s 超时累加 -> 退出挂起 5s。
        if (ct.IsCancellationRequested)
        {
            // 仅当轮才清队归还：定位复位后采样队列可能已属新一轮（复位自身会清队），
            // 旧循环不得抽干新采样；Stop/Dispose 取消时仍由本循环归还残留帧。
            if (Volatile.Read(ref _runId) == runId)
            {
                while (_sampleQueue.TryDequeue(out var f) && f != null)
                    ReturnFrame(f);
            }
            return false;
        }

        // 先出首帧以确定小量子采样数上限（采样率跨流可能变化，故每流首帧懒初始化一次）
        if (!_sampleQueue.TryDequeue(out var head) || head is null)
            return true;
        if (_submitChunkSamples == 0)
        {
            _submitChunkSamples = Math.Max(MinChunkSamples, (int)(head.SampleRate * MaxSubmitChunkMs / 1000.0));
            _supplySampleRate = head.SampleRate;
        }

        var batch = new List<AudioFrame>(1) { head };
        int chunkSamples = head.FrameCount;
        while (_sampleQueue.TryDequeue(out var f) && f != null)
        {
            batch.Add(f);
            chunkSamples += f.FrameCount;
            if (chunkSamples >= _submitChunkSamples)
                break; // 达小量子上限即停，剩余帧留队列供下一轮循环提交
        }
        if (AudioDiagEnabled)
        {
            var subStart = Stopwatch.GetTimestamp();
            SubmitBatch(batch, ct);
            _lastSubmitEndTs = Stopwatch.GetTimestamp();
            var subMs = Stopwatch.GetElapsedTime(subStart).TotalMilliseconds;
            if (subMs > 80)
                _logger.LogWarning("[AUDIO-DIAG] SubmitBatch 阻塞 {Ms}ms（WaitForBufferSpace 设备节奏，属正常）", subMs);
        }
        else
        {
            SubmitBatch(batch, ct);
            _lastSubmitEndTs = Stopwatch.GetTimestamp();
        }

        // 供给速率仪表窗口（5s）：提交采样数 除以 墙钟 = 实时百分比。均匀吞吐亏损（调度延迟摊进
        // 每个提交周期）不产生离散缺口，唯此指标显形——速率 <100% -> 本循环上游（包供给/解码）不足；
        // 约等于100% 而设备仍欠载 -> 消费/记账侧。与 [OPENSLES-pace] 欠载占比对表。
        _supplySubmittedSamples += chunkSamples;
        int sqNow = _sampleQueue.Count;
        if (sqNow < _supplyQueueMin) _supplyQueueMin = sqNow;
        if (sqNow > _supplyQueueMax) _supplyQueueMax = sqNow;
        long supplyNow = Stopwatch.GetTimestamp();
        if (_supplyWindowStartQpc == 0)
            _supplyWindowStartQpc = supplyNow;
        double supplyWinSec = Stopwatch.GetElapsedTime(_supplyWindowStartQpc, supplyNow).TotalSeconds;
        if (supplyWinSec >= 5.0 && _supplySampleRate > 0 && _supplySubmittedSamples > 0)
        {
            double supplyRate = _supplySubmittedSamples / (supplyWinSec * _supplySampleRate) * 100.0;
            int pktMinShown = _diagPacketDepthMin == int.MaxValue ? -1 : _diagPacketDepthMin;
            _logger.LogInformation(
                "[AUDIO-SUPPLY] 窗口={Sec:F1}s 提交采样={N}（速率 {Rate:F0}% 实时）解码包={P} 包通道最小={PkMin} 采样队列 min/max={Lo}/{Hi}",
                supplyWinSec, _supplySubmittedSamples, supplyRate, _supplyDecodedPackets, pktMinShown, _supplyQueueMin, _supplyQueueMax);
            _supplyWindowStartQpc = supplyNow;
            _supplySubmittedSamples = 0; _supplyDecodedPackets = 0;
            _diagPacketDepthMin = int.MaxValue;
            _supplyQueueMin = int.MaxValue; _supplyQueueMax = 0;
        }
        return true;
    }

    /// <summary>
    /// 整批提交解码帧。先逐帧做变换链，再对实际输出更新主时钟并通知观察者，
    /// 再一次性交给输出（支持 <see cref="IBatchAudioSubmit"/> 时折叠为单次 STA 往返，否则退回逐帧 Submit）。
    /// 帧所有权始终在本方法（pipeline 线程）内归还到池，绝不跨线程归还（帧壳与重置回调非线程安全）。
    /// </summary>
    internal void SubmitBatch(List<AudioFrame> batch, CancellationToken ct = default,
        Action<AudioFrame>? audioDataObserver = null)
    {
        if (batch.Count == 0) return;

        var prepared = new List<AudioFrame>(batch.Count);
        var observer = audioDataObserver ?? _audioDataSink;
        List<AudioFrame>? toOutput = null;
        bool stretchActive = false;
        int consumed = 0;
        // prepared 只收本方法仍持有所有权的帧：变换按契约在调用时接管并释放旧输入，返回值才归本方法持有。
        // 因此任一时刻每个输入槽最多只有一帧归本方法所有，绝不会把已释放的中间帧重复入表。
        List<AudioFrame>? stretched = null;
        int handedOff = 0;
        try
        {
            // 预处理只完成变换链；主时钟与数据事件在确认实际输出帧后逐帧执行。
            foreach (var frame in batch)
            {
                consumed++;
                AudioFrame? current = frame;
                if (_transforms != null)
                {
                    foreach (var transform in _transforms)
                    {
                        // 调用瞬间输入所有权即移交变换（无论返回新帧、null 或抛异常，输入都由变换释放）；
                        // 先把 current 置空，异常路径便不会把已移交的输入再归还一次。
                        var input = current!;
                        current = null;
                        current = transform(input);
                        if (current == null)
                        {
                            _logger.LogWarning("音频变换链丢弃帧（返回 null），跳过提交");
                            goto nextFrame;
                        }
                    }
                }
                prepared.Add(current!);
            nextFrame: ;
            }

            // 时间拉伸展开级（倍速）：输出帧按原始媒体时间打标、样本数 = 拉伸后。1->N，
            // 故不能塞进 1->1 变换链，须独立展开级；主时钟只按这些实际输出帧推进。
            stretchActive = _timeStretch != null && _timeStretch.IsAvailable
                && Math.Abs(_clock.Speed - 1.0f) > float.Epsilon;
            if (stretchActive)
            {
                bool activateStretch = !_stretchEngaged;
                stretched = new List<AudioFrame>();
                if (_timeStretch!.Rate != _clock.Speed)
                {
                    var transitionTail = _timeStretch.ChangeRate(_clock.Speed);
                    SubmitStretchTransitionTail(transitionTail, observer, ct);
                }
                if (activateStretch && prepared.Count > 0)
                    _timeStretch.Reanchor(prepared[0].Timestamp);
                _stretchEngaged = true;
                foreach (var f in prepared)
                {
                    // 所有权在调用瞬间移交：Process 无论正常返回还是抛异常都 Dispose 输入帧，
                    // 故先计数再调用——否则抛异常的那一帧会在 finally 被再次归还（壳复活入池）。
                    handedOff++;
                    stretched.AddRange(_timeStretch.Process(f));
                }
                prepared.Clear(); // 原始帧所有权已转移，本方法不再持有
                toOutput = stretched;
            }
            else if (_stretchEngaged)
            {
                // 非 1x 回 1x 时立即冲刷旧拉伸尾巴并重新锚定时间轴，不能滞留到下一次切速或 EOF。
                var tail = _timeStretch!.Flush();
                _timeStretch.Reset();
                _stretchEngaged = false;
                toOutput = prepared;
                SubmitStretchTransitionTail(tail, observer, ct);
            }
            else
            {
                toOutput = prepared;
            }

            foreach (var f in toOutput)
            {
                _synchronizer.OnAudioFrameSubmitted(f);
                NotifyAudioObservers(f, observer);
            }

            if (_output is IBatchAudioSubmit batched)
                batched.SubmitBatch(toOutput, ct);
            else
                foreach (var f in toOutput)
                    _output.Submit(f);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 提交失败是设备/后端故障，必须上抛给消费循环按故障路径收敛（Faulted -> Error 态），
            // 不得吞错后继续空转：主时钟已停走而循环仍在读包，会表现为无限假播放。
            // 取消（Stop/Dispose）时 WasapiRenderLoop 已静默中断提交，被 when 过滤属正常路径。
            _logger.LogError(ex, "音频批提交失败");
            throw;
        }
        finally
        {
            // 帧所有权始终在 pipeline 线程归还（帧壳与重置回调非线程安全，严禁跨线程归还）。
            // 无论成功、失败还是中途异常，凡本方法已取得所有权的帧都必须在此归还，否则原生缓冲泄漏。
            if (toOutput != null)
            {
                // 拉伸帧为引擎新建（非池租借），直接 Dispose；原始帧走池归还。
                if (stretchActive)
                    foreach (var f in toOutput)
                        f.Dispose();
                else
                    foreach (var f in toOutput)
                        ReturnFrame(f);
            }
            else
            {
                // 未产出最终 toOutput 即中断：前 handedOff 个 prepared 已移交 Process 释放；
                // 其余 prepared 与尚未开始变换的原始 batch[i] 仍归本方法归还，各恰好归还一次。
                for (int i = handedOff; i < prepared.Count; i++)
                    ReturnFrame(prepared[i]);
                for (int i = consumed; i < batch.Count; i++)
                    ReturnFrame(batch[i]);
                if (stretched is not null)
                    foreach (var f in stretched)
                        f.Dispose();
            }
        }
    }

    /// <summary>提交切速点之前的旧倍速尾帧，并释放其所有权。</summary>
    /// <param name="tail">旧倍速尾帧。</param>
    /// <param name="observer">实际输出 PCM 的观察者。</param>
    /// <param name="ct">本轮音频提交取消令牌。</param>
    private void SubmitStretchTransitionTail(IReadOnlyList<AudioFrame> tail, Action<AudioFrame>? observer,
        CancellationToken ct)
    {
        try
        {
            foreach (var f in tail)
            {
                ct.ThrowIfCancellationRequested();
                _synchronizer.OnAudioFrameSubmitted(f);
                NotifyAudioObservers(f, observer);
                _output.Submit(f);
            }
        }
        finally
        {
            DisposeFrames(tail);
        }
    }

    private static void DisposeFrames(IReadOnlyList<AudioFrame> frames)
    {
        foreach (var frame in frames)
            frame.Dispose();
    }

    private void NotifyAudioObservers(AudioFrame frame, Action<AudioFrame>? observer)
    {
        if (observer is null) return;
        foreach (Action<AudioFrame> handler in observer.GetInvocationList())
        {
            try { handler(frame); }
            catch (Exception ex) { _logger.LogWarning(ex, "AudioDataAvailable 订阅者异常已隔离"); }
        }
    }

    /// <summary>
    /// 流末冲刷时间拉伸尾巴：把引擎内部缓冲残留的拉伸帧提交给输出（按原始媒体时间打标，
    /// 逐帧 SyncTo 推进主时钟到真实末端），随后归还。仅在拉伸 engaged 时调用。
    /// </summary>
    private void FlushStretchTail(CancellationToken ct)
    {
        if (_timeStretch == null || !_timeStretch.IsAvailable || !_stretchEngaged)
            return;
        var tail = _timeStretch.Flush();
        try
        {
            foreach (var f in tail)
            {
                // 取消（Stop/定位复位）后不再向设备提交旧轮尾巴，也不得再推进主时钟；
                // 剩余帧由 finally 统一释放。
                ct.ThrowIfCancellationRequested();
                _synchronizer.OnAudioFrameSubmitted(f);
                NotifyAudioObservers(f, _audioDataSink);
                _output.Submit(f);
            }
        }
        finally
        {
            DisposeFrames(tail);
            _stretchEngaged = false;
        }
    }
}
