namespace LingFan.Media.Abstractions;

/// <summary>CPU 借用帧的隔离资源。每次分发拥有独立像素副本，回调结束后释放。</summary>
internal sealed class BorrowedSoftwareFrameResource : ISoftwareFrameResource
{
    private readonly SoftwareFrameResource _copy;

    internal BorrowedSoftwareFrameResource(SoftwareFrameResource source)
    {
        if (!source.TryCopy(out IFrameResource? resource) || resource is not SoftwareFrameResource copy)
            throw new InvalidOperationException("无法为借用帧创建隔离的 CPU 像素副本。");
        _copy = copy;
    }

    /// <inheritdoc/>
    public int Width => _copy.Width;

    /// <inheritdoc/>
    public int Height => _copy.Height;

    /// <inheritdoc/>
    public PixelFormat Format => _copy.Format;

    /// <inheritdoc/>
    public ReadOnlyMemory<byte> ReadOnlyData => _copy.Data;

    /// <inheritdoc/>
    public VideoColorInfo? ColorInfo => _copy.ColorInfo;

    /// <inheritdoc/>
    public int Stride => _copy.Stride;

    /// <inheritdoc/>
    public bool TryCopy(out IFrameResource? copy) => _copy.TryCopy(out copy);

    /// <inheritdoc/>
    public void Dispose() => _copy.Dispose();
}
