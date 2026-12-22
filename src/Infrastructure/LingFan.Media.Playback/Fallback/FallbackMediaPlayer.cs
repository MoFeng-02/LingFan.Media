using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Playback;

/// <summary>
/// 回退包装播放器：转发 <see cref="IMediaPlayer"/> 全部成员到运行时选定的后端 player。
/// 自身不持有任何后端逻辑，仅在 <see cref="OpenAsync"/> 时按 <see cref="BackendFallbackMediaPlayerFactory.Backends"/> 注册顺序尝试后端组并回退。
/// </summary>
/// <remarks>
/// <para>每个播放独立：本实例只持有一个 <c>_active</c> 后端 player，不共享状态。</para>
/// <para>线程安全：公共成员可在任意线程调用。打开与释放共享 <c>_gate</c> 状态锁，OpenAsync 之间由 <c>_openLock</c> 串行化；
/// 释放标志先置位，在途 Open 完成路径发现已释放后自行释放候选并抛 <see cref="ObjectDisposedException"/>。</para>
/// <para>帧/数据输出通道：video 经 <see cref="VideoFrameAvailable"/>、audio 经 <see cref="AudioDataAvailable"/> 对外分发，与有头无头无关——有头即 UI 控件级 Present Sink 订阅消费。</para>
/// </remarks>
public sealed partial class FallbackMediaPlayer : IMediaPlayer
{
    private readonly BackendFallbackMediaPlayerFactory _owner;
    private readonly ILogger? _logger;

    // 保护 _active、_disposed、_openFailure、_inFlightOpens/_opensDrained 与本地偏好字段。
    // 持有本锁时只访问后端的同步内存属性与事件订阅/退订，不 await、不调用释放路径。
    private readonly object _gate = new();

    // OpenAsync 之间的串行化锁：并发打开按到达顺序依次执行「换源重新打开」。
    // 从不使用 AvailableWaitHandle（无原生资源），不 Dispose，避免与迟到等待者竞态。
    private readonly SemaphoreSlim _openLock = new(1, 1);

    private IMediaPlayer? _active;
    private bool _disposed;

    // 已进入 OpenAsync 且尚未退出的调用数；DisposeAsync 等其归零，确保在途候选全部收尾。
    private int _inFlightOpens;
    private TaskCompletionSource? _opensDrained;

    // 全后端打开失败后的终态错误（State/ErrorOccurred 对外口径）：
    // 失败不静默——State 报 Error、ErrorOccurred 补发，直到下次 OpenAsync 才清除。
    private MediaErrorEventArgs? _openFailure;

    // Open 前可设置的本地偏好，Open 后透传到 _active。
    private float _volume = 1f;
    private bool _isMuted;
    private float _playbackRate = 1f;
    private ProcessingMode _mode = ProcessingMode.RealTime;

    /// <summary>
    /// 初始化 <see cref="FallbackMediaPlayer"/> 的新实例（尚未打开，后端选择推迟到 <see cref="OpenAsync"/>）。
    /// </summary>
    /// <param name="owner">所属回退调度工厂；提供后端组列表与选择缓存。</param>
    /// <param name="logger">可选日志器。</param>
    public FallbackMediaPlayer(BackendFallbackMediaPlayerFactory owner, ILogger? logger)
    {
        _owner = owner;
        _logger = logger;
    }

    /// <summary>释放标志的跨线程快照；写入在 <c>_gate</c> 内完成。</summary>
    private bool IsDisposed => Volatile.Read(ref _disposed);

    /// <inheritdoc />
    public MediaState State
    {
        get
        {
            lock (_gate)
                return _openFailure is not null ? MediaState.Error : _active?.State ?? MediaState.Stopped;
        }
    }

    /// <inheritdoc />
    public TimeSpan Position
    {
        get { lock (_gate) return _active?.Position ?? TimeSpan.Zero; }
    }

    /// <inheritdoc />
    public TimeSpan Duration
    {
        get { lock (_gate) return _active?.Duration ?? TimeSpan.Zero; }
    }

    /// <inheritdoc />
    public IMediaSession? Session
    {
        get { lock (_gate) return _active?.Session; }
    }

    /// <inheritdoc />
    public long VideoDroppedFrames
    {
        get { lock (_gate) return _active?.VideoDroppedFrames ?? 0; }
    }

    /// <inheritdoc />
    public float Volume
    {
        get { lock (_gate) return _active?.Volume ?? _volume; }
        set { lock (_gate) { _volume = value; if (_active is not null) _active.Volume = value; } }
    }

    /// <inheritdoc />
    public bool IsMuted
    {
        get { lock (_gate) return _active?.IsMuted ?? _isMuted; }
        set { lock (_gate) { _isMuted = value; if (_active is not null) _active.IsMuted = value; } }
    }

    /// <inheritdoc />
    public float PlaybackRate
    {
        get { lock (_gate) return _active?.PlaybackRate ?? _playbackRate; }
        set
        {
            // 与核心播放器同口径拒绝非法值：否则非法速率被暂存，待 Open 后补投时才在每个后端上
            // 抛出，被回退逻辑误判为「后端不支持」。
            if (!float.IsFinite(value) || value <= 0f)
                throw new ArgumentOutOfRangeException(nameof(value), value, "播放速率必须是大于 0 的有限值。");
            lock (_gate)
            {
                _playbackRate = value;
                if (_active is not null) _active.PlaybackRate = value;
            }
        }
    }

    /// <inheritdoc />
    public ProcessingMode Mode
    {
        get { lock (_gate) return _active?.Mode ?? _mode; }
        set { lock (_gate) { _mode = value; if (_active is not null) _active.Mode = value; } }
    }

    /// <inheritdoc />
    public Task PlayAsync()
    {
        IMediaPlayer? active;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            active = _active;
        }
        return active?.PlayAsync()
               ?? throw new InvalidOperationException("尚未打开媒体源，不允许播放（须先成功调用 OpenAsync）。");
    }

    /// <inheritdoc />
    public Task PauseAsync()
    {
        IMediaPlayer? active;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            active = _active;
        }
        return active?.PauseAsync() ?? Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken ct = default)
    {
        IMediaPlayer? active;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            active = _active;
        }
        return active?.StopAsync(ct) ?? Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task SeekAsync(TimeSpan position, CancellationToken ct = default)
    {
        IMediaPlayer? active;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            active = _active;
        }
        return active?.SeekAsync(position, ct)
               ?? throw new InvalidOperationException("尚未打开媒体源，不允许定位（须先成功调用 OpenAsync）。");
    }

    /// <inheritdoc />
    public event EventHandler<MediaStateChangedEventArgs> StateChanged = delegate { };

    /// <inheritdoc />
    public event EventHandler<MediaErrorEventArgs> ErrorOccurred = delegate { };

    /// <inheritdoc />
    public event EventHandler<TimeSpan> PositionChanged = delegate { };

    /// <inheritdoc />
    public event EventHandler<SubtitleFrame?> SubtitleReceived = delegate { };

    /// <inheritdoc />
    public event Action<AudioFrame>? AudioDataAvailable;

    /// <inheritdoc />
    public event Action<VideoFrame>? VideoFrameAvailable;

    private void AttachEvents(IMediaPlayer inner)
    {
        inner.StateChanged += OnStateChanged;
        inner.ErrorOccurred += OnErrorOccurred;
        inner.PositionChanged += OnPositionChanged;
        inner.SubtitleReceived += OnSubtitleReceived;
        inner.AudioDataAvailable += OnAudioDataAvailable;
        inner.VideoFrameAvailable += OnVideoFrameAvailable;
    }

    private void DetachEventsFrom(IMediaPlayer inner)
    {
        inner.StateChanged -= OnStateChanged;
        inner.ErrorOccurred -= OnErrorOccurred;
        inner.PositionChanged -= OnPositionChanged;
        inner.SubtitleReceived -= OnSubtitleReceived;
        inner.AudioDataAvailable -= OnAudioDataAvailable;
        inner.VideoFrameAvailable -= OnVideoFrameAvailable;
    }

    // 事件 sender 统一为包装层自身（this）：消费方持有的 IMediaPlayer 即本实例，
    // 不应暴露底层易变的 inner；避免底层误传 null 时 sender! 强转非空的风险。
    // 转发运行在 inner 的事件引发点（可能是管线线程）：本层订阅者异常不得逃逸回 inner，
    // 逐订阅者隔离，后续订阅者仍收到事件。
    private void OnStateChanged(object? sender, MediaStateChangedEventArgs e)
    {
        foreach (EventHandler<MediaStateChangedEventArgs> handler in StateChanged.GetInvocationList())
        {
            try
            {
                handler(this, e);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "StateChanged 订阅者异常已隔离（{Old} -> {New}）", e.OldState, e.NewState);
            }
        }
    }
    private void OnErrorOccurred(object? sender, MediaErrorEventArgs e) => ErrorOccurred(this, e);
    private void OnPositionChanged(object? sender, TimeSpan e) => PositionChanged(this, e);
    private void OnSubtitleReceived(object? sender, SubtitleFrame? e) => SubtitleReceived(this, e);
    private void OnAudioDataAvailable(AudioFrame f) => AudioDataAvailable?.Invoke(f);
    private void OnVideoFrameAvailable(VideoFrame f) => VideoFrameAvailable?.Invoke(f);

    /// <inheritdoc />
    public void Dispose()
    {
        var (active, _) = BeginDispose();
        if (active is not null)
        {
            try { active.Dispose(); }
            catch { /* NativeCallGate 兜底 */ }
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        var (active, drain) = BeginDispose();
        ValueTask activeDispose = ValueTask.CompletedTask;
        if (active is not null)
        {
            try { activeDispose = active.DisposeAsync(); }
            catch { /* NativeCallGate 兜底 */ }
        }
        if (drain is null)
            return activeDispose;
        return AwaitDisposeAndDrainAsync(activeDispose, drain);
    }

    private static async ValueTask AwaitDisposeAndDrainAsync(ValueTask activeDispose, Task drain)
    {
        try
        {
            await activeDispose.ConfigureAwait(false);
        }
        finally
        {
            // 在途 Open 完成后自行释放候选并退出；等待它归零，保证返回时没有仍会写回状态的打开路径。
            try { await drain.ConfigureAwait(false); }
            catch { }
        }
    }

    /// <summary>
    /// 置位释放标志并摘下当前活动后端与在途 Open 收尾任务；之后不再有新的 Open 进入。
    /// </summary>
    private (IMediaPlayer? Active, Task? Drain) BeginDispose()
    {
        lock (_gate)
        {
            Volatile.Write(ref _disposed, true);
            var active = _active;
            if (active is not null)
            {
                DetachEventsFrom(active);
                _active = null;
            }
            Task? drain = null;
            if (_inFlightOpens > 0)
                drain = (_opensDrained ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
            return (active, drain);
        }
    }
}
