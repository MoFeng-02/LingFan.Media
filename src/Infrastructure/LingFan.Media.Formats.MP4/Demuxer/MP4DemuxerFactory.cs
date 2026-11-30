namespace LingFan.Media.Formats.MP4.Demuxer;

/// <summary>
/// <see cref="IMediaDemuxerFactory"/> 的自研 MP4 实现。
/// </summary>
/// <remarks>
/// <para>DI 生命周期：Singleton 工厂，无状态；每次 Create 返回新实例（Session 级）。</para>
/// <para>纯托管零原生依赖：构造与创建均不触碰任何原生库（「注册 不等于 加载」天然成立）。</para>
/// <para>Create 同步无 I/O；CreateAsync 为接口契约，返回已完成任务（非伪异步）。</para>
/// </remarks>
internal sealed class MP4DemuxerFactory : IMediaDemuxerFactory
{
    private readonly ILoggerFactory _loggerFactory;

    /// <summary>以日志工厂构造。</summary>
    /// <param name="loggerFactory">日志工厂。</param>
    public MP4DemuxerFactory(ILoggerFactory loggerFactory)
    {
        _loggerFactory = loggerFactory;
    }

    /// <inheritdoc/>
    public IMediaDemuxer Create(IMediaStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return new MP4Demuxer(_loggerFactory.CreateLogger<MP4Demuxer>());
    }

    /// <inheritdoc/>
    public Task<IMediaDemuxer> CreateAsync(IMediaStream stream, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(Create(stream));
    }
}