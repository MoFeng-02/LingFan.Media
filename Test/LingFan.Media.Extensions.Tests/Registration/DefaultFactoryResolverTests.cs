using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Composition;
using LingFan.Media.Core;
using LingFan.Media.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LingFan.Media.Extensions.Tests.Registration;

/// <summary>
/// 默认渲染器/音频输出选择：<see cref="MediaOptions.DefaultVideoRenderer"/> 与
/// <see cref="MediaOptions.DefaultAudioOutput"/> 必须真实参与组合根选择（未配置保持最后注册者胜出），
/// 未注册的配置类型告警后回退，不得让默认选项静默失效。
/// </summary>
public sealed class DefaultFactoryResolverTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>未配置默认类型：维持最后注册者胜出的既有选择。</summary>
    [Fact]
    public void Resolve_NoPreference_ReturnsLastRegistered()
    {
        using var provider = BuildProvider([typeof(AlphaVideoRendererFactory), typeof(BetaVideoRendererFactory)]);

        var selected = DefaultFactoryResolver.Resolve<IVideoRendererFactory>(provider, null, "视频渲染器");

        selected.Should().BeSameAs(provider.GetRequiredService<BetaVideoRendererFactory>());
    }

    /// <summary>配置了默认类型：选择该类型对应的已注册工厂，而不是最后注册的那个。</summary>
    [Fact]
    public void Resolve_PreferredType_ReturnsMatchingFactory()
    {
        using var provider = BuildProvider([typeof(AlphaVideoRendererFactory), typeof(BetaVideoRendererFactory)]);

        var selected = DefaultFactoryResolver.Resolve<IVideoRendererFactory>(
            provider, typeof(AlphaVideoRendererFactory), "视频渲染器");

        selected.Should().BeSameAs(provider.GetRequiredService<AlphaVideoRendererFactory>());
    }

    /// <summary>配置的类型未注册：回退到最后注册者并记录警告，不抛异常。</summary>
    [Fact]
    public void Resolve_PreferredTypeMissing_FallsBackToLastAndLogsWarning()
    {
        var loggerFactory = new RecordingLoggerFactory();
        using var provider = BuildProvider(
            [typeof(AlphaVideoRendererFactory), typeof(BetaVideoRendererFactory)], loggerFactory);

        var selected = DefaultFactoryResolver.Resolve<IVideoRendererFactory>(
            provider, typeof(MissingRendererFactory), "视频渲染器");

        selected.Should().BeSameAs(provider.GetRequiredService<BetaVideoRendererFactory>());
        loggerFactory.Warnings.Should().ContainSingle();
        loggerFactory.Warnings[0].Should().Contain(nameof(MissingRendererFactory));
    }

    /// <summary>该契约没有注册实现：返回 null（纯音频/纯视频单路装配合法）。</summary>
    [Fact]
    public void Resolve_NoRegistrations_ReturnsNull()
    {
        using var provider = BuildProvider();

        DefaultFactoryResolver.Resolve<IVideoRendererFactory>(
            provider, typeof(AlphaVideoRendererFactory), "视频渲染器").Should().BeNull();
    }

    /// <summary>
    /// 经 AddLingFanMedia 组合根真实打开一次：配置的默认视频渲染器与默认音频输出必须被选中并创建，
    /// 仅靠注册顺序胜出的实现不得被调用。
    /// </summary>
    [Fact]
    public async Task AddLingFanMedia_ConfiguredDefaults_SelectConfiguredRenderersDuringOpen()
    {
        var alpha = new AlphaVideoRendererFactory();
        var beta = new BetaVideoRendererFactory();
        var gamma = new GammaAudioOutputFactory();
        var delta = new DeltaAudioOutputFactory();

        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddLingFanMedia(o =>
        {
            o.DefaultVideoRenderer = alpha.GetType();
            o.DefaultAudioOutput = gamma.GetType();
        });
        services.AddSingleton<IVideoRendererFactory>(alpha);
        services.AddSingleton<IVideoRendererFactory>(beta);
        services.AddSingleton<IAudioOutputFactory>(gamma);
        services.AddSingleton<IAudioOutputFactory>(delta);
        services.AddSingleton<IMediaStreamFactory>(new StubStreamFactory());
        services.AddSingleton<IMediaDemuxerFactory>(new StubDemuxerFactory());
        services.AddSingleton<IVideoDecoderFactory>(new StubVideoDecoderFactory());
        services.AddSingleton<IAudioDecoderFactory>(new StubAudioDecoderFactory());

        await using var provider = services.BuildServiceProvider();
        var player = provider.GetRequiredService<IMediaPlayerFactory>().Create();
        await using var _ = player;

        await player.OpenAsync(new StubSource(), Ct);

        alpha.CreateCount.Should().Be(1, "配置的默认视频渲染器应被选中");
        beta.CreateCount.Should().Be(0, "仅后注册的渲染器不得覆盖显式默认");
        gamma.CreateCount.Should().Be(1, "配置的默认音频输出应被选中");
        delta.CreateCount.Should().Be(0, "仅后注册的音频输出不得覆盖显式默认");
    }

    private static ServiceProvider BuildProvider(
        Type[]? factoryTypes = null, ILoggerFactory? loggerFactory = null)
    {
        var services = new ServiceCollection();
        if (loggerFactory is not null)
            services.AddSingleton(loggerFactory);
        foreach (Type type in factoryTypes ?? [])
        {
            services.AddSingleton(type);
            services.AddSingleton<IVideoRendererFactory>(sp =>
                (IVideoRendererFactory)sp.GetRequiredService(type));
        }
        return services.BuildServiceProvider();
    }

    private sealed class RecordingLoggerFactory : ILoggerFactory
    {
        public List<string> Warnings { get; } = [];

        public ILogger CreateLogger(string categoryName) => new RecordingLogger(Warnings);
        public void AddProvider(ILoggerProvider provider) { }
        public void Dispose() { }

        private sealed class RecordingLogger(List<string> warnings) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (logLevel == LogLevel.Warning)
                    warnings.Add(formatter(state, exception));
            }
        }
    }

    private sealed class MissingRendererFactory : IVideoRendererFactory
    {
        public IVideoRenderer Create() => throw new NotSupportedException();
    }

    private sealed class AlphaVideoRendererFactory : IVideoRendererFactory
    {
        public int CreateCount { get; private set; }
        public IVideoRenderer Create()
        {
            CreateCount++;
            return new RecordingRenderer();
        }
    }

    private sealed class BetaVideoRendererFactory : IVideoRendererFactory
    {
        public int CreateCount { get; private set; }
        public IVideoRenderer Create()
        {
            CreateCount++;
            return new RecordingRenderer();
        }
    }

    private sealed class RecordingRenderer : IVideoRenderer
    {
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Attach(IRenderTarget target) { }
        public void Detach() { }
        public void Present(VideoFrame frame) { }
        public void Clear() { }
        public TimeSpan PresentationLatency => TimeSpan.Zero;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class GammaAudioOutputFactory : IAudioOutputFactory
    {
        public int CreateCount { get; private set; }
        public IAudioOutput Create()
        {
            CreateCount++;
            return new RecordingAudioOutput();
        }
    }

    private sealed class DeltaAudioOutputFactory : IAudioOutputFactory
    {
        public int CreateCount { get; private set; }
        public IAudioOutput Create()
        {
            CreateCount++;
            return new RecordingAudioOutput();
        }
    }

    private sealed class RecordingAudioOutput : IAudioOutput
    {
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Initialize(int sampleRate, int channels) { }
        public void Submit(AudioFrame frame) { }
        public void Pause() { }
        public void Resume() { }
        public void Flush() { }
        public TimeSpan GetPlaybackPosition() => TimeSpan.Zero;
        public TimeSpan Latency => TimeSpan.Zero;
        public float Volume { get; set; } = 1f;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubSource : IMediaSource
    {
        public MediaSourceType Type => MediaSourceType.Network;
        public string Identifier => "stub://default-selection";
    }

    private sealed class StubStream : IMediaStream
    {
        public int Read(Span<byte> buffer) => 0;
        public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => ValueTask.FromResult(0);
        public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;
        public long Length => 0;
        public long Position => 0;
        public bool CanSeek => true;
        public string? Location => null;
        public long Seek(long offset, SeekOrigin origin) => offset;
        public IReadOnlyDictionary<string, string>? SuggestedOpenHeaders => null;
        public void Close() { }
    }

    private sealed class StubStreamFactory : IMediaStreamFactory
    {
        public IMediaStream Create(IMediaSource source) => new StubStream();
        public Task<IMediaStream> CreateAsync(IMediaSource source, CancellationToken ct = default)
            => Task.FromResult<IMediaStream>(new StubStream());
    }

    private sealed class StubDemuxerFactory : IMediaDemuxerFactory
    {
        public IMediaDemuxer Create(IMediaStream stream) => new StubDemuxer();
        public Task<IMediaDemuxer> CreateAsync(IMediaStream stream, CancellationToken ct = default)
            => Task.FromResult<IMediaDemuxer>(new StubDemuxer());
    }

    private sealed class StubDemuxer : IMediaDemuxer
    {
        private static readonly MediaTrack VideoTrack = new()
        {
            Index = 0,
            Type = TrackType.Video,
            VideoCodec = VideoCodec.H264,
            IsDefault = true,
        };

        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task OpenAsync(IMediaStream stream, CancellationToken ct = default) => Task.CompletedTask;
        public IReadOnlyList<MediaTrack> Tracks => [VideoTrack];
        public MediaMetadata Metadata => new() { Duration = TimeSpan.FromSeconds(5) };
        public ValueTask<MediaPacket?> ReadPacketAsync(CancellationToken ct = default)
            => ValueTask.FromResult<MediaPacket?>(null);
        public Task<bool> SeekAsync(TimeSpan position, CancellationToken ct = default) => Task.FromResult(true);
        public void Close() { }
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubVideoDecoderFactory : IVideoDecoderFactory
    {
        public IVideoDecoder Create(VideoCodec codec, VideoSettings settings) => new StubVideoDecoder();
        public Task<IVideoDecoder> CreateAsync(VideoCodec codec, VideoSettings settings, CancellationToken ct = default)
            => Task.FromResult<IVideoDecoder>(new StubVideoDecoder());
    }

    private sealed class StubVideoDecoder : IVideoDecoder
    {
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Initialize(VideoCodec codec, VideoSettings settings) { }
        public ValueTask<VideoFrame?> DecodeAsync(MediaPacket packet) => ValueTask.FromResult<VideoFrame?>(null);
        public ValueTask<VideoFrame?> FlushAsync() => ValueTask.FromResult<VideoFrame?>(null);
        public void Reset() { }
        public VideoCodec Codec => VideoCodec.H264;
        public bool IsHardwareAccelerated => false;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubAudioDecoderFactory : IAudioDecoderFactory
    {
        public IAudioDecoder Create(AudioCodec codec, AudioSettings settings) => new StubAudioDecoder();
        public Task<IAudioDecoder> CreateAsync(AudioCodec codec, AudioSettings settings, CancellationToken ct = default)
            => Task.FromResult<IAudioDecoder>(new StubAudioDecoder());
    }

    private sealed class StubAudioDecoder : IAudioDecoder
    {
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Initialize(AudioCodec codec, AudioSettings settings) { }
        public ValueTask<AudioFrame?> DecodeAsync(MediaPacket packet) => ValueTask.FromResult<AudioFrame?>(null);
        public ValueTask<AudioFrame?> FlushAsync() => ValueTask.FromResult<AudioFrame?>(null);
        public void Reset() { }
        public AudioCodec Codec => AudioCodec.AAC;
        public int OutputSampleRate => 48000;
        public int OutputChannels => 2;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
