using LingFan.Media.Backends.Apple.Decoders;

namespace LingFan.Media.Backends.Apple.Decoders;

/// <summary>
/// <see cref="AppleAudioDecoder"/> 的工厂（<see cref="IAudioDecoderFactory"/>）。
/// </summary>
/// <remarks>
/// <para>Singleton 工厂，无状态。每次 Create/CreateAsync 返回新实例。</para>
/// <para>依赖倒置：仅依赖 <see cref="AppleBackend"/> 与 <see cref="ILoggerFactory"/>，绝不引用 Renderers。</para>
/// </remarks>
internal sealed class AppleAudioDecoderFactory : IAudioDecoderFactory
{
    private readonly AppleBackend _backend;
    private readonly ILoggerFactory _loggerFactory;

    /// <summary>初始化工厂的新实例。</summary>
    public AppleAudioDecoderFactory(AppleBackend backend, ILoggerFactory loggerFactory)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _loggerFactory = loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory));
    }

    /// <inheritdoc/>
    /// <remarks>工厂负责 Initialize（与 MF/Android 工厂同构）：MediaPlayer 经 CreateAsync 取得已初始化解码器。</remarks>
    public IAudioDecoder Create(AudioCodec codec, AudioSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var decoder = new AppleAudioDecoder(_backend, _loggerFactory.CreateLogger<AppleAudioDecoder>());
        decoder.Initialize(codec, settings);
        return decoder;
    }

    /// <inheritdoc/>
    public Task<IAudioDecoder> CreateAsync(AudioCodec codec, AudioSettings settings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ct.ThrowIfCancellationRequested();
        var decoder = new AppleAudioDecoder(_backend, _loggerFactory.CreateLogger<AppleAudioDecoder>());
        decoder.Initialize(codec, settings);
        return Task.FromResult<IAudioDecoder>(decoder);
    }
}
