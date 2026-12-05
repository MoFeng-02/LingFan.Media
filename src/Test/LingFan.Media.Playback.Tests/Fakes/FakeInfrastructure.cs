using LingFan.Media.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace LingFan.Media.Playback.Tests.Fakes
{
    /// <summary>
    /// 可控的服务提供者：按类型（含 keyed "composer"）返回预先装配的实例。
    /// </summary>
    /// <remarks>
    /// 回退调度器只通过 <see cref="IServiceProvider"/> 做两件事——取 keyed composer、
    /// 取各后端的工厂集合。用这个替身就能在不装配 DI 容器的前提下把「注册顺序」
    /// 这一关键输入摆成任意形状，容器本身的初始化顺序不在本模块的测试范围内。
    /// </remarks>
    internal sealed class FakeServiceProvider : IServiceProvider, IKeyedServiceProvider
    {
        private readonly Dictionary<Type, object> _services = [];
        private readonly Dictionary<(Type Type, object? Key), object> _keyed = [];

        /// <summary>注册一个按类型解析的服务。</summary>
        public FakeServiceProvider Add(Type type, object instance)
        {
            _services[type] = instance;
            return this;
        }

        /// <summary>注册一个按 key 解析的服务。</summary>
        public FakeServiceProvider AddKeyed(Type type, object? key, object instance)
        {
            _keyed[(type, key)] = instance;
            return this;
        }

        /// <summary>注册一组后端工厂（顺序即回退顺位）。</summary>
        public FakeServiceProvider AddFactories<T>(params T[] factories) where T : class
            => Add(typeof(IEnumerable<T>), factories);

        /// <inheritdoc />
        public object? GetService(Type serviceType)
            => _services.TryGetValue(serviceType, out var instance) ? instance : null;

        /// <inheritdoc />
        public object? GetKeyedService(Type serviceType, object? serviceKey)
            => _keyed.TryGetValue((serviceType, serviceKey), out var instance) ? instance : null;

        /// <inheritdoc />
        public object GetRequiredKeyedService(Type serviceType, object? serviceKey)
            => GetKeyedService(serviceType, serviceKey)
               ?? throw new InvalidOperationException($"未注册 keyed 服务 {serviceType.Name}（key={serviceKey}）。");
    }

    /// <summary>按装配脚本逐个创建播放器替身的 composer，记录每个被创建的后端名与顺序。</summary>
    /// <remarks>
    /// 回退调度的核心断言是「按什么顺序试了哪些后端、失败的是否被释放」，
    /// 因此这里不只创建实例，还把整条尝试轨迹留下来。
    /// </remarks>
    internal sealed class FakeComposerFactory : IMediaPlayerFactory
    {
        /// <summary>按解封装工厂决定返回哪个替身；返回 null 表示该组不可创建。用例可随时改写。</summary>
        public Func<IMediaDemuxerFactory, IMediaPlayer?> Selector { get; set; } = _ => null;

        /// <summary>创建过的播放器，按调用顺序。</summary>
        public List<FakeMediaPlayer> Created { get; } = [];

        /// <summary>每次 Create 传入的四个工厂（用于断言分组结果被原样透传）。</summary>
        public List<BackendDescriptor> Requests { get; } = [];

        /// <summary>显式指定后端组的调用次数。</summary>
        public int ExplicitCreateCount { get; private set; }

        /// <inheritdoc />
        public IMediaPlayer Create() => throw new NotSupportedException("回退调度只用显式后端组创建播放器。");

        /// <inheritdoc />
        public IMediaPlayer Create(
            IMediaDemuxerFactory demuxerFactory,
            IVideoDecoderFactory? videoDecoderFactory,
            IAudioDecoderFactory? audioDecoderFactory,
            ISubtitleDecoderFactory? subtitleDecoderFactory = null)
        {
            ExplicitCreateCount++;
            Requests.Add(new BackendDescriptor(
                BackendGrouping.NameOf(demuxerFactory),
                demuxerFactory,
                videoDecoderFactory,
                audioDecoderFactory,
                subtitleDecoderFactory));

            var player = Selector(demuxerFactory);
            if (player is FakeMediaPlayer fake) Created.Add(fake);
            return player ?? throw new NotSupportedException("该后端组在本次用例中被设定为不可创建。");
        }
    }

    /// <summary>可编排的格式探测器：返回预设的 (容器, 编码)，并记录调用次数。</summary>
    internal sealed class FakeFormatDetector : IFormatDetector
    {
        /// <summary>探测结果；<see cref="MediaFormatProfile"/> 由用例设置。</summary>
        public MediaFormatProfile Profile { get; set; } = new(ContainerFormat.Unknown, VideoCodec.Unknown);

        /// <summary>探测时抛出的异常；null 表示正常返回。</summary>
        public Exception? ThrowOnDetect { get; set; }

        /// <summary>探测调用次数。</summary>
        public int DetectCount { get; private set; }

        /// <inheritdoc />
        public MediaFormatProfile DetectProfile(IMediaStream stream)
        {
            DetectCount++;
            if (ThrowOnDetect is not null) throw ThrowOnDetect;
            return Profile;
        }

        /// <inheritdoc />
        public Task<MediaFormatProfile> DetectProfileAsync(IMediaStream stream, CancellationToken ct = default)
            => Task.FromResult(DetectProfile(stream));
    }

    /// <summary>可编排的流工厂：每次返回一个新的探测流替身，并记录被关闭的流。</summary>
    internal sealed class FakeStreamFactory : IMediaStreamFactory
    {
        /// <summary>创建时抛出的异常；null 表示正常返回。</summary>
        public Exception? ThrowOnCreate { get; set; }

        /// <summary>创建次数。</summary>
        public int CreateCount { get; private set; }

        /// <summary>已创建且随后被关闭的流。</summary>
        public List<StubMediaStream> Created { get; } = [];

        /// <inheritdoc />
        public IMediaStream Create(IMediaSource source) => CreateCore();

        /// <inheritdoc />
        public Task<IMediaStream> CreateAsync(IMediaSource source, CancellationToken ct = default)
            => Task.FromResult(CreateCore());

        private IMediaStream CreateCore()
        {
            CreateCount++;
            if (ThrowOnCreate is not null) throw ThrowOnCreate;
            var stream = new StubMediaStream();
            Created.Add(stream);
            return stream;
        }
    }

    /// <summary>探测用的空流替身：只记录 Close 是否被调用，不承载任何数据。</summary>
    internal sealed class StubMediaStream : IMediaStream
    {
        private long _position;

        /// <summary>Close 被调用的次数。</summary>
        public int CloseCount { get; private set; }

        /// <inheritdoc />
        public long Length => 0;

        /// <inheritdoc />
        public long Position => _position;

        /// <inheritdoc />
        public bool CanSeek => true;

        /// <inheritdoc />
        public string? Location => null;

        /// <inheritdoc />
        public IReadOnlyDictionary<string, string>? SuggestedOpenHeaders => null;

        /// <inheritdoc />
        public int Read(Span<byte> buffer) => 0;

        /// <inheritdoc />
        public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
            => ValueTask.FromResult(0);

        /// <inheritdoc />
        public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;

        /// <inheritdoc />
        public long Seek(long offset, SeekOrigin origin)
        {
            _position = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                _ => offset,
            };
            return _position;
        }

        /// <inheritdoc />
        public void Close() => CloseCount++;
    }
}
