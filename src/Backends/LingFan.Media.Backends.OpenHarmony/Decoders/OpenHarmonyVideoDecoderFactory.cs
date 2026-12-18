namespace LingFan.Media.Backends.OpenHarmony.Decoders;

/// <summary>
/// OpenHarmony 视频解码器工厂（Singleton，无状态）。每次 Create() 返回新实例（Session 级）。
/// </summary>
internal sealed class OpenHarmonyVideoDecoderFactory : IVideoDecoderFactory
{
    private readonly OpenHarmonyBackend _backend;
    private readonly ILoggerFactory _loggerFactory;

    /// <summary>初始化工厂的新实例。</summary>
    /// <param name="backend">后端入口。</param>
    /// <param name="loggerFactory">日志工厂。</param>
    public OpenHarmonyVideoDecoderFactory(OpenHarmonyBackend backend, ILoggerFactory loggerFactory)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _loggerFactory = loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory));
    }

    /// <inheritdoc/>
    /// <remarks>工厂负责 Initialize（与 Apple/MF/Android 工厂同构）：MediaPlayer 经 CreateAsync 取得已初始化解码器。</remarks>
    public IVideoDecoder Create(VideoCodec codec, VideoSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var decoder = new OpenHarmonyVideoDecoder(_backend, _loggerFactory.CreateLogger<OpenHarmonyVideoDecoder>());
        decoder.Initialize(codec, settings);
        return decoder;
    }

    /// <inheritdoc/>
    public Task<IVideoDecoder> CreateAsync(VideoCodec codec, VideoSettings settings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ct.ThrowIfCancellationRequested();
        var decoder = new OpenHarmonyVideoDecoder(_backend, _loggerFactory.CreateLogger<OpenHarmonyVideoDecoder>());
        decoder.Initialize(codec, settings);
        return Task.FromResult<IVideoDecoder>(decoder);
    }
}