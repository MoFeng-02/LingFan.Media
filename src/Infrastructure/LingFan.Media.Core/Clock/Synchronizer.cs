namespace LingFan.Media.Core;

/// <summary>
/// 音视频同步协调器。协调 <see cref="IMediaClock"/> 与 VideoPipeline / AudioPipeline，
/// 决定视频帧是否呈现/等待/丢弃。
/// </summary>
/// <remarks>
/// <para>不持有管线引用——Synchronizer 只做决策，管线轮询 <see cref="CheckVideoFrame"/> 获取决策。</para>
/// <para>线程安全：<see cref="CheckVideoFrame"/> 从视频管线线程调用，</para>
/// <para><see cref="OnAudioFrameSubmitted"/> 从音频线程调用，两者通过 Clock 的锁间接同步。</para>
/// </remarks>
public sealed class Synchronizer
{
    private readonly IMediaClock _clock;
    private readonly TimeSpan _audioLatency;
    private Func<TimeSpan>? _latencyProvider;
    private bool _realTimeSync = true;

    // 音画同步：视频帧「提前多少调用 Present」= 渲染后端真实「Present->上屏」延迟，
    // 由 VideoPipeline 按 IVideoRenderer.PresentationLatency 注入（D3D11 取固定 40ms，无头=0）。
    // 呈现偏移取渲染器的真实上屏延迟；SyncThreshold(50ms) 是同步门限，不可当提前量，否则视频系统性提前。
    private TimeSpan _presentationLatency = TimeSpan.FromMilliseconds(1000.0 / 60.0);

    /// <summary>
    /// 主时钟位置源（可选）。若设置，则 <see cref="CheckVideoFrame"/> 直接以该源返回的位置为准，
    /// 不读 <see cref="_clock"/>，且 <see cref="OnAudioFrameSubmitted"/> 不硬跳时钟
    /// （避免批内逐帧 SyncTo 的突发锯齿 —— 见 <see cref="ClockTuning"/> 说明）。
    /// <para>典型用法：塞入 <c>() => audioOutput.GetPlaybackPositionDirect()</c>，
    /// 即设备真实播放游标，平滑且随缓冲耗尽自然停摆。</para>
    /// </summary>
    private Func<TimeSpan>? _masterClockProvider;

    /// <summary>
    /// 初始化 <see cref="Synchronizer"/> 的新实例。
    /// </summary>
    /// <param name="clock">媒体时钟。</param>
    /// <param name="audioLatency">音频输出延迟（来自 IAudioOutput.Latency 或播放配置，默认 Zero）。</param>
    public Synchronizer(IMediaClock clock, TimeSpan audioLatency = default)
    {
        _clock = clock;
        _audioLatency = audioLatency;
    }

    /// <summary>
    /// 是否启用音视频实时同步（默认 true）。设 false（最快模式）时
    /// <see cref="CheckVideoFrame"/> 直接放行所有视频帧，不做 Wait / Drop 决策。
    /// </summary>
    public bool RealTimeSync
    {
        get => _realTimeSync;
        set => _realTimeSync = value;
    }

    /// <summary>
    /// 视频帧「提前多少调用 Present」的偏移量 = 渲染后端真实「Present->上屏」延迟
    /// （详见 <see cref="IVideoRenderer.PresentationLatency"/>）。默认一个刷新周期(60Hz)，由视频管线注入真实值。
    /// <para><b>这是音画对齐的真正依据</b>：帧在 audioClock 到达 PTS 前「本延迟」时刻调用 Present，
    /// 像素恰在 PTS 时可见。与 <see cref="MediaClock.SyncThreshold"/>（同步门限）无关。</para>
    /// </summary>
    public TimeSpan PresentationLatency
    {
        get => _presentationLatency;
        set => _presentationLatency = value >= TimeSpan.Zero ? value : TimeSpan.Zero;
    }

    /// <summary>
    /// 设置主时钟位置源（真实播放位置驱动）。传入 <c>null</c> 恢复为 <see cref="_clock"/> 驱动。
    /// </summary>
    /// <param name="provider">返回当前主时钟位置（通常为音频设备真实播放游标）。</param>
    public void SetMasterClockProvider(Func<TimeSpan>? provider)
    {
        _masterClockProvider = provider;
        // 诊断提示：音频真实播放游标接管主时钟后，OnAudioFrameSubmitted 会旁路批内 SyncTo，
        // 故 ClockJumpRecorder 收不到样本（_count==0）。标记此模式，使 [CLOCK] 快照如实打印
        // "音频时钟已驱动"，而非误导性的"音频未驱动时钟"。
        if (provider != null)
            PacingDiagnostics.Clock.MarkAudioDriven();
    }

    /// <summary>
    /// 设置实时延迟源（可选）。设置后提交进度校准按每次调用取真实在途延迟，
    /// 替代构造期的固定 <c>audioLatency</c>——起播缓冲未满与收尾排空阶段在途量显著小于容量估算，
    /// 固定值会使主时钟在这些阶段落后真实可闻位置（视频提前呈现、收尾音频拖尾）。
    /// 传入 <c>null</c> 恢复固定延迟口径。真实播放游标模式（<see cref="SetMasterClockProvider"/>）不受影响。
    /// </summary>
    /// <param name="provider">返回当前真实在途延迟（通常为 IAudioOutput.CurrentLatency）。</param>
    public void SetLatencyProvider(Func<TimeSpan>? provider) => _latencyProvider = provider;

    /// <summary>当前生效的音频延迟：实时延迟源优先，未设置或非法值（负数）回落固定估算。</summary>
    private TimeSpan EffectiveLatency
    {
        get
        {
            var p = _latencyProvider;
            if (p is null) return _audioLatency;
            TimeSpan v = p();
            // 防御：负读数不采信（设备属性读失败等），回落固定估算；
            // 在途量合法地可超过容量估算（设备自身处理延迟叠加），不设上限
            return v >= TimeSpan.Zero ? v : _audioLatency;
        }
    }

    /// <summary>
    /// 音频帧提交通知，更新主时钟。
    /// </summary>
    /// <param name="frame">已提交的音频帧。</param>
    /// <remarks>
    /// 音频是主时钟来源。等价于以音频输出播放位置为基准：
    /// clock.Position = audioOutput.PlaybackPosition - audioOutput.Latency。
    /// <para>若已切到 <see cref="_masterClockProvider"/> 驱动（真实播放位置），本方法直接返回 ——
    /// 不由"已提交末端时间"在批内逐帧硬跳时钟，故无锯齿波。</para>
    /// <para>输出延迟按当前倍率折算成媒体时间后才扣除，见 <see cref="ToMediaTime"/>。</para>
    /// </remarks>
    public void OnAudioFrameSubmitted(AudioFrame frame)
    {
        // 已切到真实播放位置主时钟：批提交内的逐帧硬跳是锯齿成因，直接跳过。
        if (_masterClockProvider != null)
            return;

        // 以音频帧的结束时间戳减去输出延迟，校准到"实际听到"的时间点
        _clock.SyncTo(frame.Timestamp + frame.Duration - ToMediaTime(EffectiveLatency));
    }

    /// <summary>把设备在途的实时延迟折算成媒体时间：乘当前倍率。</summary>
    /// <remarks>帧时间戳与帧时长都是媒体时间，而输出延迟是设备按实时播放的在途时长；
    /// 倍速下同一段在途音频代表的媒体时长 = 实时时长 x 倍率，不折算会让主时钟在非 1 倍速时
    /// 系统性偏离可闻位置，并在倍率回到 1 时表现为一次位置台阶。倍率为 0 或非法时不折算，按原速口径。</remarks>
    /// <param name="realLatency">设备在途的实时延迟。</param>
    private TimeSpan ToMediaTime(TimeSpan realLatency)
    {
        float rate = _clock.Speed;
        if (!(rate > 0f) || !float.IsFinite(rate) || rate == 1.0f)
            return realLatency;

        return TimeSpan.FromTicks((long)(realLatency.Ticks * rate));
    }

    /// <summary>
    /// 检查视频帧是否该呈现。
    /// </summary>
    /// <param name="frame">待检查的视频帧。</param>
    /// <returns>同步动作决策。</returns>
    public SyncAction CheckVideoFrame(VideoFrame frame)
    {
        // 最快模式：关掉音视频同步，所有视频帧直接放行（不判 Wait/Drop），
        // 适用于无头批量处理（转码 / 离线 ML），避免帧被实时时钟卡住。
        if (!_realTimeSync)
            return SyncAction.Present;

        var videoTime = frame.Timestamp;
        var clockTime = _masterClockProvider != null
            ? _masterClockProvider() - _audioLatency   // 真实播放游标（latency 实际为 0，此处仅保持设计对称）
            : _clock.Position;
        var delta = videoTime - clockTime;

        if (delta > _presentationLatency)
        {
            // 视频超前时钟超过「真实上屏延迟」-> 等待（帧留队头，待时钟追近到 PTS-上屏延迟再呈现）
            return SyncAction.Wait;
        }

        if (delta < -_clock.DropThreshold)
        {
            // 视频严重落后 -> 丢帧
            return SyncAction.Drop;
        }

        // 在阈值内 -> 立即呈现
        return SyncAction.Present;
    }

    /// <summary>
    /// 当前主时钟时间（与 <see cref="CheckVideoFrame"/> 内部计算**完全一致**）。
    /// 供视频管线做帧精确等待时复用同一时间源，避免判据分裂；
    /// 亦供管线宿主的时长收尾门控读取（同源判定，不另立时钟）。
    /// </summary>
    public TimeSpan CurrentMasterTime => GetCurrentMasterTime();

    /// <summary>
    /// 当前主时钟时间（与 <see cref="CheckVideoFrame"/> 内部计算**完全一致**）。
    /// 供视频管线做帧精确等待时复用同一时间源，避免判据分裂。
    /// </summary>
    internal TimeSpan GetCurrentMasterTime()
    {
        return _masterClockProvider != null
            ? _masterClockProvider() - _audioLatency
            : _clock.Position;
    }

    /// <summary>
    /// 同步阈值：视频超前主时钟超过此值才判 <see cref="SyncAction.Wait"/>。
    /// </summary>
    internal TimeSpan SyncThreshold => _clock.SyncThreshold;

    /// <summary>
    /// Seek 协调。跳转时钟并标记需要 flush 管线。
    /// </summary>
    /// <param name="position">目标位置。</param>
    /// <remarks>
    /// Synchronizer 只跳转时钟，管线 flush 由调用方（MediaPlayer.SeekAsync）负责。
    /// </remarks>
    public void OnSeek(TimeSpan position)
    {
        _clock.SeekTo(position);
    }
}
