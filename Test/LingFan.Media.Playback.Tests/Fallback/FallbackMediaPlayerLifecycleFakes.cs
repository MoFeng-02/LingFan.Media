using LingFan.Media.Abstractions;
using LingFan.Media.Playback.Tests.Fakes;
using Microsoft.Extensions.DependencyInjection;
using AudioFakes = LingFan.Media.Playback.Tests.Fakes.Audio;
using VideoFakes = LingFan.Media.Playback.Tests.Fakes.Video;

namespace LingFan.Media.Playback.Tests.Fallback;

/// <summary>生命周期测试装配：注册 Alpha/Beta 后端工厂、脚本化 composer 与可选格式探测依赖。</summary>
internal sealed class LifecycleFixture
{
    public LifecycleFixture(bool registerBeta = true)
    {
        Composer.Selector = _ => new ControllableMediaPlayer("Alpha");
        Provider = new FakeServiceProvider();
        if (registerBeta)
            Provider.AddFactories<IMediaDemuxerFactory>(new AlphaDemuxerFactory(), new BetaDemuxerFactory());
        else
            Provider.AddFactories<IMediaDemuxerFactory>(new AlphaDemuxerFactory());
        Provider.AddFactories<IVideoDecoderFactory>(new VideoFakes.AlphaDecoderFactory());
        Provider.AddFactories<IAudioDecoderFactory>(new AudioFakes.AlphaDecoderFactory());
        Provider.AddFactories<ISubtitleDecoderFactory>();
        Provider.AddKeyed(typeof(IMediaPlayerFactory), "composer", Composer);
        Factory = new BackendFallbackMediaPlayerFactory(
            Provider, loggerFactory: null, new FakeStreamFactory(), new FakeFormatDetector(), preferredBackend: null);
    }

    public FakeServiceProvider Provider { get; }

    public ScriptedComposerFactory Composer { get; } = new();

    public BackendFallbackMediaPlayerFactory Factory { get; }

    public FallbackMediaPlayer CreatePlayer() => (FallbackMediaPlayer)Factory.Create();
}

/// <summary>按用例脚本返回测试播放器并记录创建顺序的 composer。</summary>
internal sealed class ScriptedComposerFactory : IMediaPlayerFactory
{
    public Func<IMediaDemuxerFactory, IMediaPlayer?> Selector { get; set; } = _ => null;

    public List<ControllableMediaPlayer> Created { get; } = [];

    public IMediaPlayer Create() => throw new NotSupportedException("回退调度只用显式后端组创建播放器。");

    public IMediaPlayer Create(
        IMediaDemuxerFactory demuxerFactory,
        IVideoDecoderFactory? videoDecoderFactory,
        IAudioDecoderFactory? audioDecoderFactory,
        ISubtitleDecoderFactory? subtitleDecoderFactory = null)
    {
        var player = Selector(demuxerFactory) ?? throw new NotSupportedException("该后端组在本次用例中不可创建。");
        if (player is ControllableMediaPlayer controllable)
        {
            lock (Created)
                Created.Add(controllable);
        }
        return player;
    }
}

/// <summary>可门控打开、记录释放次数的测试替身；会话实例按创建区分，用于断言活动后端归属。</summary>
internal sealed class ControllableMediaPlayer : IMediaPlayer
{
    private readonly TaskCompletionSource _openStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _openGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly bool _gated;
    private readonly object _gate = new();
    private readonly TaskCompletionSource _playStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _playGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _seekStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _seekGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Exception? _openFailure;
    private MediaState _state = MediaState.Idle;
    private float _volume = 1f;

    public ControllableMediaPlayer(string backendName, bool gated = false, Exception? openFailure = null)
    {
        BackendName = backendName;
        _gated = gated;
        _openFailure = openFailure;
        Session = new TestSession(backendName);
    }

    public string BackendName { get; }

    public Task OpenStarted => _openStarted.Task;

    public int OpenCount { get; private set; }

    public int DisposeCount { get; private set; }

    public int DisposeAsyncCount { get; private set; }

    public bool IsDisposed => DisposeCount + DisposeAsyncCount > 0;

    public void ReleaseOpen() => _openGate.TrySetResult();

    public MediaState State
    {
        get => _state;
        set => _state = value;
    }

    public TimeSpan Position { get; set; }

    public TimeSpan Duration { get; set; }

    public float Volume
    {
        get => _volume;
        set
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            _volume = value;
        }
    }

    public bool IsMuted { get; set; }

    public float PlaybackRate { get; set; } = 1f;

    public ProcessingMode Mode { get; set; } = ProcessingMode.RealTime;

    public IMediaSession? Session { get; set; }

    public long VideoDroppedFrames { get; set; }

    public async Task OpenAsync(IMediaSource source, CancellationToken ct = default)
    {
        OpenCount++;
        _openStarted.TrySetResult();
        if (_gated)
            await _openGate.Task.WaitAsync(ct).ConfigureAwait(false);
        if (_openFailure is not null)
            throw _openFailure;
        _state = MediaState.Playing;
    }

    public bool GatePlayEntry { get; init; }

    public Task PlayStarted => _playStarted.Task;

    public void ReleasePlay() => _playGate.TrySetResult();

    public bool GateSeekCompletion { get; init; }

    public Task SeekStarted => _seekStarted.Task;

    public void ReleaseSeek() => _seekGate.TrySetResult();

    public Task PlayAsync()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (!GatePlayEntry) return Task.CompletedTask;
        _playStarted.TrySetResult();
        _playGate.Task.GetAwaiter().GetResult();
        lock (_gate)
            ObjectDisposedException.ThrowIf(IsDisposed, this);
        return Task.CompletedTask;
    }

    public Task PauseAsync() => Task.CompletedTask;

    public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;

    public Task SeekAsync(TimeSpan position, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (!GateSeekCompletion) return Task.CompletedTask;
        _seekStarted.TrySetResult();
        return _seekGate.Task.WaitAsync(ct);
    }

    public event EventHandler<MediaStateChangedEventArgs> StateChanged = delegate { };

    public event EventHandler<MediaErrorEventArgs> ErrorOccurred = delegate { };

    public event EventHandler<TimeSpan> PositionChanged = delegate { };

    public event EventHandler<SubtitleFrame?> SubtitleReceived = delegate { };

    public event Action<AudioFrame>? AudioDataAvailable;

    public event Action<VideoFrame>? VideoFrameAvailable;

    public void RaisePositionChanged(TimeSpan position) => PositionChanged(this, position);

    public void RaiseStateChanged(MediaState oldState, MediaState newState)
        => StateChanged(this, new MediaStateChangedEventArgs(oldState, newState));

    public void RaiseAudioFrame(AudioFrame frame) => AudioDataAvailable?.Invoke(frame);

    public void RaiseVideoFrame(VideoFrame frame) => VideoFrameAvailable?.Invoke(frame);

    public void Dispose()
    {
        lock (_gate)
        {
            DisposeCount++;
            _state = MediaState.Stopped;
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            DisposeAsyncCount++;
            _state = MediaState.Stopped;
        }
        return ValueTask.CompletedTask;
    }
}

/// <summary>无 I/O 的最小会话替身，仅用于区分活动后端归属。</summary>
internal sealed class TestSession : IMediaSession
{
    public TestSession(string identifier)
    {
        Source = new TestMediaSource(identifier);
        Metadata = new MediaMetadata();
    }

    public IMediaSource Source { get; }

    public MediaMetadata Metadata { get; }

    public IReadOnlyList<MediaTrack> VideoTracks => [];

    public IReadOnlyList<MediaTrack> AudioTracks => [];

    public IReadOnlyList<MediaTrack> SubtitleTracks => [];

    public MediaTrack? SelectedVideoTrack { get; set; }

    public MediaTrack? SelectedAudioTrack { get; set; }

    public MediaTrack? SelectedSubtitleTrack { get; set; }

    public TimeSpan Duration => TimeSpan.Zero;

    public bool IsLive => false;

    public Task CloseAsync(CancellationToken ct = default) => Task.CompletedTask;
}
