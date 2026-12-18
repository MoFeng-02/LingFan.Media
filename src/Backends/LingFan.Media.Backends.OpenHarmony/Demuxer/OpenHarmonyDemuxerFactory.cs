namespace LingFan.Media.Backends.OpenHarmony.Demuxer;

/// <summary>
/// OpenHarmony 解封装器工厂（Singleton，无状态）。每次 Create() 返回新实例（Session 级）。
/// </summary>
internal sealed class OpenHarmonyDemuxerFactory : IMediaDemuxerFactory
{
    private readonly OpenHarmonyBackend _backend;
    private readonly ILoggerFactory _loggerFactory;

    /// <summary>初始化工厂的新实例。</summary>
    /// <param name="backend">后端入口。</param>
    /// <param name="loggerFactory">日志工厂。</param>
    public OpenHarmonyDemuxerFactory(OpenHarmonyBackend backend, ILoggerFactory loggerFactory)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _loggerFactory = loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory));
    }

    /// <inheritdoc/>
    public IMediaDemuxer Create(IMediaStream stream)
        => new OpenHarmonyDemuxer(_backend, _loggerFactory.CreateLogger<OpenHarmonyDemuxer>());

    /// <inheritdoc/>
    public Task<IMediaDemuxer> CreateAsync(IMediaStream stream, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(Create(stream)); // 纯内存构造，无 I/O
    }
}