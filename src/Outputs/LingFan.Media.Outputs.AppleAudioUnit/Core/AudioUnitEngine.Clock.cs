using System.Runtime.Versioning;

namespace LingFan.Media.Outputs.AppleAudioUnit;

/// <summary>
/// 时钟与延迟查询分部：播放游标、容量延迟与真实在途延迟（部分类，由 AudioUnitEngine.cs 按职责拆分，编译期等价）。
/// </summary>
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("ios")]
[SupportedOSPlatform("maccatalyst")]
public sealed unsafe partial class AudioUnitEngine
{
    /// <summary>重播（Ended-&gt;Playing）主时钟归零：仅重置记账，不动设备状态（残留尾音由设备自然放完）。</summary>
    public void ResetPlaybackClock()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Interlocked.Exchange(ref _framesRendered, 0);
        Interlocked.Exchange(ref _anchorMediaTicks, long.MinValue);
    }

    /// <summary>播放位置：本遍播放首帧媒体 PTS 锚点 + 渲染回调已消费帧数换算时长（同步、纯内存）。</summary>
    public TimeSpan GetPlaybackPosition()
    {
        if (!_initialized || _sampleRate <= 0) return TimeSpan.Zero;
        long anchor = Interlocked.Read(ref _anchorMediaTicks);
        if (anchor == long.MinValue) return TimeSpan.Zero; // 尚无音频提交：主时钟保持 0
        long frames = Interlocked.Read(ref _framesRendered);
        long consumedTicks = (long)(frames * (double)TimeSpan.TicksPerSecond / _sampleRate);
        return TimeSpan.FromTicks(anchor + consumedTicks);
    }

    /// <summary>延迟估算：环形缓冲容量时长（装配期固定口径；实时在途量见 <see cref="CurrentLatency"/>）。</summary>
    public TimeSpan Latency
    {
        get
        {
            if (!_initialized || _sampleRate <= 0 || _bytesPerFrame <= 0) return TimeSpan.Zero;
            return TimeSpan.FromSeconds((double)(_ring.Length / _bytesPerFrame) / _sampleRate);
        }
    }

    /// <summary>
    /// 当前真实在途延迟：环形缓冲未消费数据时长 + 设备处理延迟（kAudioUnitProperty_Latency，初始化时读取一次）。
    /// 渲染回调消费即离开环形缓冲进入设备，设备段延迟由单元属性给出；起播未满与收尾排空阶段
    /// 本值显著小于容量估算，主时钟按它校准可消除收尾段视频提前/音频拖尾。
    /// </summary>
    public TimeSpan CurrentLatency
    {
        get
        {
            if (!_initialized || _sampleRate <= 0 || _bytesPerFrame <= 0) return TimeSpan.Zero;
            int pending;
            lock (_gate) pending = _count;
            double ringSeconds = (double)(pending / _bytesPerFrame) / _sampleRate;
            return TimeSpan.FromSeconds(ringSeconds + _deviceLatencySeconds);
        }
    }
}