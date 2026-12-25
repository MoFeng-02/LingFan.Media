using Microsoft.Extensions.Logging;
using LingFan.Media.Core.Platform;

namespace LingFan.Media.Core;

/// <summary>
/// 媒体播放器实现。整个媒体系统的最高层组件，协调所有子组件完成播放。
/// </summary>
/// <remarks>
/// <para>线程安全：公共方法线程安全，可在任意线程调用。</para>
/// <para>Session 级对象（Clock/BufferManager/Synchronizer/Pipeline/Decoder/Renderer/Output）
/// 在 OpenAsync 中延迟创建，不在构造函数中。</para>
/// <para>DisposeAsync 分步释放（步骤见 MediaPlayer.DisposeEntry.cs），每步独立 try-catch 不中断。</para>
/// <para>同步 Dispose 兜底做自己的同步清理路径，禁止 DisposeAsync().GetResult()（伪异步）。</para>
/// </remarks>
public sealed partial class MediaPlayer : IMediaPlayer
{
    private readonly IMediaStreamFactory _streamFactory;
    private readonly IMediaDemuxerFactory _demuxerFactory;
    private readonly IVideoDecoderFactory? _videoDecoderFactory;
    private readonly IAudioDecoderFactory? _audioDecoderFactory;
    private readonly ISubtitleDecoderFactory? _subtitleDecoderFactory;
    private readonly IVideoRendererFactory? _videoRendererFactory;
    private readonly IAudioOutputFactory? _audioOutputFactory;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<MediaPlayer> _logger;
    private readonly MediaPlayerOptions _options;

    // Session 级对象（OpenAsync 中延迟创建）
    private IMediaStream? _stream;
    private IMediaDemuxer? _demuxer;
    private MediaSession? _session;
    private MediaClock? _clock;
    private BufferManager? _bufferManager;
    private Synchronizer? _synchronizer;
    private FrameQueue? _frameQueue;
    private SampleQueue? _sampleQueue;
    private IVideoDecoder? _videoDecoder;
    private IAudioDecoder? _audioDecoder;
    private ISubtitleDecoder? _subtitleDecoder;
    private IVideoRenderer? _videoRenderer;
    private IAudioOutput? _audioOutput;
    private VideoPipeline? _videoPipeline;
    private AudioPipeline? _audioPipeline;
    private SubtitleProcessor? _subtitleProcessor;
    private MediaPipelineHost? _pipelineHost;

    // 音频保音调时间拉伸（倍速）。中立工厂委托注入（Core 不依赖具体引擎实现）；
    // 引擎不可用时回退已披露限制。拉伸 engaged 时旁路设备游标主钟，回退提交进度 SyncTo。
    private readonly Func<IAudioTimeStretch?>? _timeStretchFactory;
    private IAudioTimeStretch? _timeStretch;
    private bool _useAudioPlaybackClock;

    /// <summary>累计视频丢帧数（诊断/可观测性，只读转发到管线宿主）。</summary>
    public long VideoDroppedFrames => _pipelineHost?.VideoDroppedFrames ?? 0;

    /// <summary>高精度系统定时器是否已开启（配对 timeBeginPeriod / timeEndPeriod，避免泄漏）。</summary>
    private bool _hpTimerActive;
    private readonly PlaybackController _controller = new();

    // 操作级串行化锁：Open/Play/Seek/Dispose 这类装配/拆卸会话的重操作互斥执行，
    // 防止并发调用交错「停读线程/清缓冲/重填/复位管线」互相踩踏（状态标签与管线真实状况相反的半态）。
    // Pause/Stop 契约明文不阻塞（纯内存信号操作），不参与此锁——其动作逐组件线程安全，
    // 与重操作的并发由管线运行代号/暂停标志收敛。重播分支在持锁内直调 SeekCoreAsync（无锁体），
    // 不经公开 SeekAsync 入口，避免同锁自死锁。
    // 本锁不 Dispose：从未使用 AvailableWaitHandle（无原生资源），且释放须避免与迟到等待者竞态。
    private readonly SemaphoreSlim _operationLock = new(1, 1);

    // 帧对象池（Session 级）
    private FramePool<VideoFrame>? _videoFramePool;
    private FramePool<AudioFrame>? _audioFramePool;

    // 播放控制（音量/静音/速率为本地字段；状态机交由 PlaybackController）
    private float _volume = 1.0f;
    private ProcessingMode _mode = ProcessingMode.RealTime;

    // 后处理变换链（中立 BCL 委托）。由 DI/Extensions 从 Video/Audio 模块的具体
    // 处理器/音量/混音转换而来；Core 不依赖 Video/Audio 模块，避免分层倒置。
    private readonly IReadOnlyList<Func<VideoFrame, VideoFrame?>>? _videoTransforms;
    private readonly IReadOnlyList<Func<AudioFrame, AudioFrame>>? _audioTransforms;
    private readonly Action? _videoTransformsReset;
    private readonly Action? _audioTransformsReset;
    private Action<AudioFrame>? _audioDataSink;
    private readonly FrameChannel _frameChannel = new();
    private bool _isMuted;
    private float _playbackRate = 1.0f;
    private bool _hasAudioTrack;
    private Timer? _positionTimer;
    private volatile bool _disposed;
    // 释放已开始（等待操作锁之前即置位）：新到达的公开操作据此拒绝，不与释放交错。
    private volatile bool _disposeRequested;

    // 控制状态锁：保护会话组件字段的读取/应用与释放，以及 Stop/Pause 的控制请求世代与播放启动状态。
    // Open/Play/Seek/Dispose 由 _operationLock 串行化；Stop/Pause/属性 setter 契约要求不阻塞，
    // 不等待 _operationLock，改为在本锁内登记请求或快照组件引用，持锁期间只做短同步调用、不跨 await。
    private readonly object _stateLock = new();
    // 停止/暂停请求世代：非阻塞入口递增，持操作锁的启动/定位编排在每个异步边界后复查，
    // 使晚到的请求不被启动收尾覆盖（停止请求优先于播放状态发布）。
    private long _stopRequestCount;
    private long _pauseRequestCount;
    private bool _playStarting;
    // 当前播放启动编排的取消源：Stop/Dispose 取消它，使启动等待（预滚动/首帧/音频预热）及时退出。
    private CancellationTokenSource? _playStartCts;

    internal void SetClockForTests(MediaClock? clock) => _clock = clock;

    /// <summary>
    /// 初始化 <see cref="MediaPlayer"/> 的新实例。
    /// </summary>
    /// <param name="streamFactory">媒体流工厂。</param>
    /// <param name="demuxerFactory">解封装器工厂。</param>
    /// <param name="videoDecoderFactory">视频解码器工厂。</param>
    /// <param name="audioDecoderFactory">音频解码器工厂。</param>
    /// <param name="subtitleDecoderFactory">字幕解码器工厂（可为 null）。</param>
    /// <param name="videoRendererFactory">视频渲染器工厂。</param>
    /// <param name="audioOutputFactory">音频输出工厂。</param>
    /// <param name="loggerFactory">日志工厂（用于创建子组件 logger）。</param>
    /// <param name="logger">播放器日志器。</param>
    /// <param name="videoTransforms">视频后处理变换链（中立 BCL 委托，可为 null）。由 Video 模块把 <c>IVideoProcessor</c> 链转换而来，Core 不依赖 Video 模块。</param>
    /// <param name="audioTransforms">音频后处理变换链（中立 BCL 委托，可为 null）。由 Audio 模块把 <c>VolumeControl</c>/<c>IAudioEffect</c>/<c>AudioMixer</c> 转换而来，Core 不依赖 Audio 模块。</param>
    /// <param name="videoTransformsReset">视频后处理状态重置委托（中立委托，可为 null）。由 Video 模块把各 <c>IVideoProcessor.Reset</c> 合并而来，在 Seek/Flush 的解码锁内调用。</param>
    /// <param name="audioTransformsReset">音频效果状态重置委托（中立委托，可为 null）。由 Audio 模块把各 <c>IAudioEffect.Reset</c> 合并而来，Core 不依赖 Audio 模块。</param>
    /// <param name="options">播放器选项（可为 null；null 时使用默认配置）。</param>
    /// <param name="timeStretchFactory">音频保音调时间拉伸引擎工厂（中立委托，可为 null）。由提供拉伸能力的后端注册；
    /// 缺席或引擎不可用时倍速回退已披露限制。Core 不依赖具体引擎实现。</param>
    public MediaPlayer(
        IMediaStreamFactory streamFactory,
        IMediaDemuxerFactory demuxerFactory,
        IVideoDecoderFactory? videoDecoderFactory,
        IAudioDecoderFactory? audioDecoderFactory,
        ISubtitleDecoderFactory? subtitleDecoderFactory,
        IVideoRendererFactory? videoRendererFactory,
        IAudioOutputFactory? audioOutputFactory,
        ILoggerFactory loggerFactory,
        ILogger<MediaPlayer> logger,
        IReadOnlyList<Func<VideoFrame, VideoFrame?>>? videoTransforms = null,
        IReadOnlyList<Func<AudioFrame, AudioFrame>>? audioTransforms = null,
        Action? videoTransformsReset = null,
        Action? audioTransformsReset = null,
        MediaPlayerOptions? options = null,
        Func<IAudioTimeStretch?>? timeStretchFactory = null)
    {
        _streamFactory = streamFactory;
        _demuxerFactory = demuxerFactory;
        _videoDecoderFactory = videoDecoderFactory;
        _audioDecoderFactory = audioDecoderFactory;
        _subtitleDecoderFactory = subtitleDecoderFactory;
        _videoRendererFactory = videoRendererFactory;
        _audioOutputFactory = audioOutputFactory;
        _loggerFactory = loggerFactory;
        _logger = logger;
        _videoTransforms = videoTransforms;
        _audioTransforms = audioTransforms;
        _videoTransformsReset = videoTransformsReset;
        _audioTransformsReset = audioTransformsReset;
        _options = options ?? new MediaPlayerOptions();
        _timeStretchFactory = timeStretchFactory;
    }

    /// <inheritdoc />
    public MediaState State => _controller.CurrentState;

    /// <inheritdoc />
    public TimeSpan Position => _clock?.Position ?? TimeSpan.Zero;

    /// <inheritdoc />
    public TimeSpan Duration => _session?.Duration ?? TimeSpan.Zero;

    /// <inheritdoc />
    public float Volume
    {
        get => _volume;
        set
        {
            lock (_stateLock)
            {
                _volume = Math.Clamp(value, 0f, 1f);
                if (_audioOutput != null)
                    _audioOutput.Volume = _isMuted ? 0f : _volume;
            }
        }
    }

    /// <inheritdoc />
    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            lock (_stateLock)
            {
                _isMuted = value;
                if (_audioOutput != null)
                    _audioOutput.Volume = _isMuted ? 0f : _volume;
            }
        }
    }

    /// <inheritdoc />
    public float PlaybackRate
    {
        get => _playbackRate;
        set
        {
            // 非有限值与负值会把主时钟与时间拉伸带进不可恢复状态：NaN 使后续任何 Speed 赋值与
            // Pause 都抛异常，+Infinity 使 atempo 分解死循环，公开入口必须显式拒绝。
            if (!AudioPlaybackRate.IsSupported(value))
                throw new ArgumentOutOfRangeException(nameof(value), value,
                    $"播放速率必须在 {AudioPlaybackRate.Minimum} 到 {AudioPlaybackRate.Maximum} 之间。");
            lock (_stateLock)
            {
                _playbackRate = value;
                bool rateNonUnity = Math.Abs(value - 1.0f) > float.Epsilon;
                bool stretching = _timeStretch != null && _timeStretch.IsAvailable && rateNonUnity;
                // 有音频但没有拉伸能力时，整个会话保持原速，不能只让视频跟随请求速率。
                float effectiveRate = _hasAudioTrack && rateNonUnity && !stretching ? 1f : value;
                if (_clock != null)
                    _clock.Speed = effectiveRate;

                // 拉伸不可用且有音频时如实告警披露限制（契约见 IMediaPlayer.PlaybackRate remarks）。
                if (_hasAudioTrack && rateNonUnity && !stretching)
                    _logger.LogWarning("倍速 {Rate} 已设置，但音频时间拉伸不可用：有音频会话倍速暂不生效（回退限制）", value);

                // 拉伸 engaged 时旁路设备游标主钟：设备游标读的是拉伸后输出时长（= 原始媒体/Rate），
                // 直接读会慢 Rate 倍；回退提交进度 SyncTo（按原始媒体时间锚定）。Rate 回 1 恢复设备游标。
                if (_synchronizer != null)
                {
                    if (stretching)
                        _synchronizer.SetMasterClockProvider(null);
                    else if (_useAudioPlaybackClock)
                    {
                        // 快照当前输出实例：时钟提供者可能被管线线程在会话释放后调用，不得再读可被清空的字段。
                        IAudioOutput? output = _audioOutput;
                        _synchronizer.SetMasterClockProvider(() => output?.GetPlaybackPositionDirect() ?? TimeSpan.Zero);
                    }
                }
            }
        }
    }

    /// <inheritdoc />
    public ProcessingMode Mode
    {
        get => _mode;
        set
        {
            lock (_stateLock)
            {
                _mode = value;
                ApplyMode();
            }
        }
    }

    /// <summary>
    /// 将当前 <see cref="ProcessingMode"/> 应用到同步器与音频输出。
    /// 最快模式：同步器放行所有视频帧、无头音频输出不实时节流；实时模式反之。
    /// <see cref="OpenAsync"/> 中（同步器 / 音频输出已创建后）会再次调用，确保 Open 前设置的 Mode 生效。
    /// </summary>
    private void ApplyMode()
    {
        lock (_stateLock)
        {
            if (_synchronizer != null)
                _synchronizer.RealTimeSync = (_mode == ProcessingMode.RealTime);
            if (_audioOutput is IRealtimePacedOutput paced)
                paced.PaceRealTime = (_mode == ProcessingMode.RealTime);
            // 模式切换同步时长收尾门控：最快模式不判丢帧、无收尾拖延问题，门控应随模式关闭/开启。
            if (_pipelineHost != null && _session != null)
                _pipelineHost.ConfigureDurationFinale(
                    _session.IsLive ? TimeSpan.Zero : _session.Duration,
                    () => _synchronizer?.CurrentMasterTime ?? TimeSpan.Zero,
                    enabled: _mode == ProcessingMode.RealTime);
        }
    }

    /// <summary>
    /// 回灌 Open 前配置的本地设置（模式/音量/静音/倍速）到新会话的时钟与输出。
    /// 直用 <see cref="MediaPlayerFactory"/> 创建的调用方不经 Fallback 层的 ApplyLocalSettings，
    /// Open 装配完成后必须自行回灌，否则先于 Open 的设置在新会话上静默丢失。
    /// </summary>
    private void ApplyLocalSettings()
    {
        lock (_stateLock)
        {
            ApplyMode();
            Volume = _volume;
            IsMuted = _isMuted;
            PlaybackRate = _playbackRate;
        }
    }

    /// <inheritdoc />
    public IMediaSession? Session => _session;

    /// <inheritdoc />
    public event EventHandler<MediaStateChangedEventArgs>? StateChanged;

    /// <inheritdoc />
    public event EventHandler<MediaErrorEventArgs>? ErrorOccurred;

    /// <inheritdoc />
    public event EventHandler<TimeSpan>? PositionChanged;

    /// <inheritdoc />
    public event EventHandler<SubtitleFrame?>? SubtitleReceived;

    /// <inheritdoc />
    /// <remarks>
    /// 采用 <see cref="Action{AudioFrame}"/> 而非 <see cref="EventHandler{T}"/>，因为音频采样数据是
    /// 高频、纯内存、需订阅方同步借用的事件（见 AudioPipeline 的 _audioDataSink 触发点）。
    /// 订阅/退订直接转发到内部字段 <c>_audioDataSink</c>，由音频管线线程在 Submit 之前同步触发。
    /// 该事件不引入任何异步或 I/O，订阅方须只读借用并在返回前拷贝所需数据，绝对不构成伪异步。
    /// </remarks>
    public event Action<AudioFrame>? AudioDataAvailable
    {
        add => _audioDataSink += value;
        remove => _audioDataSink -= value;
    }

    /// <inheritdoc />
    public event Action<VideoFrame>? VideoFrameAvailable
    {
        add
        {
            if (value is not null) _frameChannel.Subscribe(new DelegateFrameSink(value));
        }
        remove
        {
            if (value is not null) _frameChannel.Unsubscribe(new DelegateFrameSink(value));
        }
    }

    private void TransitionState(MediaState newState)
    {
        // 委托给 PlaybackController 管理状态转换的合法性与原子性
        var oldState = _controller.CurrentState;
        if (_controller.TransitionTo(newState))
        {
            if (oldState != newState)
            {
                RaiseStateChanged(new MediaStateChangedEventArgs(oldState, newState));
            }
        }
        else
        {
            _logger.LogWarning("忽略非法播放状态转换：{From} -> {To}", oldState, newState);
        }
    }

    // StateChanged 在管线线程（自然 EOS）与用户线程均会引发：订阅者异常不得逃逸回管线或状态机，
    // 否则一个坏订阅者会令完成回调路径故障、后续订阅者收不到事件。逐订阅者隔离，异常吞入日志。
    private void RaiseStateChanged(MediaStateChangedEventArgs e)
    {
        var handlers = StateChanged;
        if (handlers is null) return;
        foreach (EventHandler<MediaStateChangedEventArgs> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(this, e);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "StateChanged 订阅者异常已隔离（{Old} -> {New}）", e.OldState, e.NewState);
            }
        }
    }

    private void OnPositionTimer(object? state)
    {
        if (_clock is null) return;
        var handlers = PositionChanged;
        if (handlers is null) return;
        var position = _clock.Position;
        foreach (EventHandler<TimeSpan> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(this, position);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "PositionChanged 订阅者异常已隔离");
            }
        }
    }

    /// <summary>
    /// 播放自然完成回调（由 <see cref="MediaPipelineHost.PlaybackCompleted"/> 在 video/audio 两管线
    /// 均耗尽流末后于管线线程触发）。冻结主时钟（Position 停在末尾，避免音频设备时钟继续推进致
    /// Position 越过时长）、归还高精度定时器、转 <see cref="MediaState.Ended"/>。
    /// 已提交的音频尾部缓冲仍由 WASAPI 设备自然放完，不被中断。
    /// </summary>
    /// <remarks>
    /// 此方法运行于管线线程，所有被调用成员（MediaClock.Pause / WinMm / PlaybackController）均线程安全。
    /// 若当前状态非 Playing（如用户在末尾刚好 Paused），状态机会忽略该转换（Paused->Ended 非法），属可接受的边界情形。
    /// </remarks>
    private void OnPlaybackCompleted(object? sender, EventArgs e)
    {
        try { _clock?.Pause(); } catch { }
        ReleaseHighPrecisionTimer();
        TransitionState(MediaState.Ended);
    }

    /// <summary>
    /// 播放故障回调（由 <see cref="MediaPipelineHost.PlaybackFaulted"/> 在任一管线因异常退出时触发）。
    /// 冻结主时钟、归还高精度定时器，上报 <see cref="MediaErrorCode.DecoderError"/> 错误并转
    /// <see cref="MediaState.Error"/>——解码失败绝不伪装成自然播放完毕（Ended）。
    /// 处理器整体防抛：运行于管线线程，订阅者异常不得逃逸回管线收尾路径。
    /// </summary>
    private void OnPlaybackFaulted(object? sender, Exception ex)
    {
        try
        {
            try { _clock?.Pause(); } catch { }
            ReleaseHighPrecisionTimer();
            var errorArgs = new MediaErrorEventArgs(
                MediaErrorCode.DecoderError, "解码失败，播放中止", ex, isFatal: true);
            _controller.OnError(errorArgs);
            TransitionState(MediaState.Error);
            RaiseErrorOccurred(errorArgs);
        }
        catch (Exception handlerEx)
        {
            _logger.LogError(handlerEx, "播放故障上报处理异常（已吞除，不影响管线收场）");
        }
    }

    private void RaiseErrorOccurred(MediaErrorEventArgs e)
    {
        var handlers = ErrorOccurred;
        if (handlers is null) return;
        foreach (EventHandler<MediaErrorEventArgs> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(this, e);
            }
            catch (Exception handlerEx)
            {
                _logger.LogWarning(handlerEx, "ErrorOccurred 订阅者异常已隔离");
            }
        }
    }

    private void OnSubtitleReceived(object? sender, SubtitleFrame? frame)
    {
        var handlers = SubtitleReceived;
        if (handlers is null) return;
        foreach (EventHandler<SubtitleFrame?> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(this, frame);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "SubtitleReceived 订阅者异常已隔离");
            }
        }
    }

    // === DisposeAsync 分步释放实现 ===

    // 渲染器生命周期：IVideoRendererFactory.Create() 每次返回新实例（共享工厂持有的 GPU 设备，
    // 独立 SwapChain/Attach 状态）。本播放器创建的 _videoRenderer 归本会话所有，释放时
    // Detach + Dispose；UI 层的 Presenter 持有各自 Create 出的实例，互不共享 Attach 状态。

    /// <summary>已释放或释放已开始时拒绝新的公开操作（与 Dispose 的等待窗口不交错）。</summary>
    private void ThrowIfDisposedOrDisposing()
    {
        if (_disposed || _disposeRequested)
            throw new ObjectDisposedException(nameof(MediaPlayer));
    }

    /// <summary>取消当前播放启动编排的等待（不等待操作锁，供 Stop/Dispose 及时中止启动）。</summary>
    private void CancelPlayStart()
    {
        // 无锁读取：释放入口在第一个 await 之前同步执行，不得被正持有状态锁的属性 setter 阻塞。
        CancellationTokenSource? cts = Volatile.Read(ref _playStartCts);
        try { cts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }
}
