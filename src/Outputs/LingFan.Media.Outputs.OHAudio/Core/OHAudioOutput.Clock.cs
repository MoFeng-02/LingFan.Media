using System.Diagnostics;

namespace LingFan.Media.Outputs.OHAudio;

// 时钟与延迟分部：播放游标（设备时间戳外推 + 回调消费帧记账）、容量延迟与真实在途延迟。
internal sealed unsafe partial class OHAudioOutput
{
    // 本遍播放首帧媒体 PTS 锚点（long.MinValue=尚无提交）
    private long _anchorMediaTicks = long.MinValue;
    // 渲染回调自环形缓冲拉取的真实 PCM 帧数（整帧累计；按 Initialize 周期单调递增，不随 Flush/重播归零）
    private long _framesRendered;
    // 渲染回调欠载补零的帧数（整帧累计；与 _framesRendered 之和即回调交给设备的总帧数）
    private long _silenceFrames;
    // 最近一次时钟复位（Flush / ResetPlaybackClock）时的 _framesRendered 快照
    private long _clockBaseFrames;
    // 设备处理延迟（秒，Initialize 时读取一次；读失败为 0）
    private double _deviceLatencySeconds;

    /// <inheritdoc/>
    public TimeSpan GetPlaybackPosition()
    {
        if (!_initialized || _sampleRate <= 0 || _bytesPerFrame <= 0)
            return TimeSpan.Zero;
        long anchor = Interlocked.Read(ref _anchorMediaTicks);
        if (anchor == long.MinValue)
            return TimeSpan.Zero; // 尚无音频提交：主时钟保持 0

        long rendered = Interlocked.Read(ref _framesRendered);
        long runRendered = Math.Max(0, rendered - Interlocked.Read(ref _clockBaseFrames));
        long frames = runRendered;

        if (TryGetPresentedFrames(rendered, out long presentedAll))
        {
            // 设备时间戳外推得到已呈送总帧数（含欠载补零帧）。总交帧数 - 已呈送数 = 设备缓冲在途帧；
            // 媒体游标从入设备真实帧数中扣除在途量，欠载补零不推高媒体进度。
            long handedAll = rendered + Interlocked.Read(ref _silenceFrames);
            long inFlight = Math.Clamp(handedAll - presentedAll, 0, handedAll);
            frames = Math.Clamp(runRendered - inFlight, 0, runRendered);
        }

        long consumedTicks = (long)(frames * (double)TimeSpan.TicksPerSecond / _sampleRate);
        return TimeSpan.FromTicks(anchor + consumedTicks);
    }

    /// <summary>读取设备时间戳并外推到当前时刻的已呈送总帧数（含欠载补零帧），上限为交给设备的总帧数。</summary>
    private bool TryGetPresentedFrames(long rendered, out long presentedAll)
    {
        presentedAll = 0;
        if (_renderer == IntPtr.Zero)
            return false;
        int ret = OH_AudioRenderer_GetTimestamp(_renderer, ClockMonotonic, out long framePosition, out long timestampNs);
        if (ret != OhAudioOk || framePosition < 0 || timestampNs <= 0)
            return false;
        // GetTimestamp 的时钟基准为 CLOCK_MONOTONIC，与 Stopwatch 同源：换算到纳秒后外推
        long nowNs = (long)(Stopwatch.GetTimestamp() * (1_000_000_000.0 / Stopwatch.Frequency));
        double elapsedNs = Math.Max(0, nowNs - timestampNs);
        double presented = framePosition + elapsedNs * _sampleRate / 1_000_000_000.0;
        long handedAll = rendered + Interlocked.Read(ref _silenceFrames);
        // 上限为实际交给设备的帧数：暂停/欠载时外推不得越过设备真实位置
        presentedAll = Math.Clamp((long)presented, 0, handedAll);
        return true;
    }

    /// <inheritdoc/>
    public void ResetPlaybackClock()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ResetClockAccounting();
    }

    /// <summary>复位播放游标记账：保留单调的全局帧计数，仅把本遍起点快照到当前并清除媒体锚点。</summary>
    private void ResetClockAccounting()
    {
        long rendered = Interlocked.Read(ref _framesRendered);
        Interlocked.Exchange(ref _clockBaseFrames, rendered);
        Interlocked.Exchange(ref _anchorMediaTicks, long.MinValue);
    }

    /// <summary>初始化时清零时钟与回调计数（初始化路径调用，尚无设备回调）。</summary>
    private void ResetCounters()
    {
        Interlocked.Exchange(ref _framesRendered, 0);
        Interlocked.Exchange(ref _silenceFrames, 0);
        Interlocked.Exchange(ref _clockBaseFrames, 0);
        Interlocked.Exchange(ref _anchorMediaTicks, long.MinValue);
        Interlocked.Exchange(ref _callbackCount, 0);
        Interlocked.Exchange(ref _callbackFaults, 0);
    }

    /// <inheritdoc/>
    /// <remarks>环形缓冲容量时长（装配期固定口径；实时在途量见 <see cref="CurrentLatency"/>）。</remarks>
    public TimeSpan Latency
    {
        get
        {
            if (!_initialized || _sampleRate <= 0 || _bytesPerFrame <= 0 || _ring.Length == 0)
                return TimeSpan.Zero;
            return TimeSpan.FromSeconds((double)(_ring.Length / _bytesPerFrame) / _sampleRate);
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// 环形缓冲内尚未被渲染回调取走的 PCM 时长 + 设备段在途时长（已交给设备但尚未被设备时间戳呈送，
    /// 含设备缓冲排队）+ 路由延迟（OH_AudioRenderer_GetLatency，初始化时读取一次）。
    /// 设备时间戳不可用时设备段仅取路由延迟。起播未满与收尾排空阶段在途量随之变化，
    /// 主时钟按它校准可消除起播突进与收尾段视频提前/音频拖尾。
    /// </remarks>
    public TimeSpan CurrentLatency
    {
        get
        {
            if (!_initialized || _sampleRate <= 0 || _bytesPerFrame <= 0)
                return TimeSpan.Zero;
            int pendingBytes;
            lock (_gate) pendingBytes = _count;
            double ringSeconds = (double)(pendingBytes / _bytesPerFrame) / _sampleRate;

            long rendered = Interlocked.Read(ref _framesRendered);
            long silence = Interlocked.Read(ref _silenceFrames);
            double deviceSeconds = _deviceLatencySeconds;
            if (TryGetPresentedFrames(rendered, out long presentedAll))
            {
                long handedAll = rendered + silence;
                long inFlight = Math.Clamp(handedAll - presentedAll, 0, handedAll);
                deviceSeconds += (double)inFlight / _sampleRate;
            }
            return TimeSpan.FromSeconds(ringSeconds + deviceSeconds);
        }
    }
}
