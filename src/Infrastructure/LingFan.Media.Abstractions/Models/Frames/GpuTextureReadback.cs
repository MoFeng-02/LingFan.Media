namespace LingFan.Media.Abstractions;

/// <summary>
/// GPU 纹理 CPU 回读结果（中立、零外部引用）。
/// </summary>
/// <remarks>
/// <para>由 <see cref="IGpuTextureResource.ReadbackToCpu"/> 返回，承载紧凑像素快照。具体格式由 <see cref="Format"/> 标识；BGRA32 的 stride 为宽 x 4，NV12/P010 的 stride 为 Y 平面每行字节数。</para>
/// <para><b>生命周期</b>：回读数据为托管 <see cref="byte"/>[] 快照，与原生 GPU 纹理解耦，调用方以 <c>using</c> 释放即可。本类型不持有原生句柄，避免与 GPU 帧资源双重释放——帧所有权始终由 VideoPipeline 的 ReturnFrame 闭环。</para>
/// <para><b>池化支持</b>：生产者可经池化构造传入 <see cref="System.Buffers.ArrayPool{T}"/> 租借数组，<see cref="Dispose"/> 时自动归还，消除每帧回读的大数组分配（1080p 每帧约 8MB，直接分配会落到 LOH）。<see cref="System.Buffers.ArrayPool{T}"/> 为 BCL 中立类型，契约层零外部引用约束不受影响。消费方必须在 <c>using</c> 作用域内完成对 <see cref="Data"/> 的读取（归还后数据失效）。</para>
/// </remarks>
public sealed class GpuTextureReadback : IDisposable
{
    private byte[]? _pooledArray;
    /// <summary>帧宽度（像素）。</summary>
    public int Width { get; }

    /// <summary>帧高度（像素）。</summary>
    public int Height { get; }

    /// <summary>回读像素格式。</summary>
    public PixelFormat Format { get; }

    /// <summary>紧凑像素数据；NV12/P010 的色度平面紧跟 Y 平面。</summary>
    public Memory<byte> Data { get; }

    /// <summary>Y 平面或主平面的每行字节数。</summary>
    public int Stride { get; }

    /// <summary>初始化回读结果。</summary>
    /// <param name="width">宽度。</param>
    /// <param name="height">高度。</param>
    /// <param name="format">回读像素格式。</param>
    /// <param name="data">像素数据（管理型 byte[]）。</param>
    /// <param name="stride">主平面每行字节数。</param>
    public GpuTextureReadback(int width, int height, PixelFormat format, byte[] data, int stride)
    {
        Width = width;
        Height = height;
        Format = format;
        Data = data;
        Stride = stride;
    }

    /// <summary>
    /// 池化构造——包装 <see cref="System.Buffers.ArrayPool{T}"/> 租借数组（租借数组通常长于所需，经 <paramref name="dataLength"/> 截取有效区间），<see cref="Dispose"/> 时自动归还池。
    /// </summary>
    /// <param name="width">宽度。</param>
    /// <param name="height">高度。</param>
    /// <param name="format">回读像素格式。</param>
    /// <param name="pooledData">自 <see cref="System.Buffers.ArrayPool{T}"/> 租借的数组（本实例接管归还责任）。</param>
    /// <param name="stride">主平面每行字节数。</param>
    /// <param name="dataLength">有效数据长度（字节）。</param>
    public GpuTextureReadback(int width, int height, PixelFormat format, byte[] pooledData, int stride, int dataLength)
    {
        ArgumentNullException.ThrowIfNull(pooledData);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(dataLength, pooledData.Length);

        Width = width;
        Height = height;
        Format = format;
        Data = new Memory<byte>(pooledData, 0, dataLength);
        Stride = stride;
        _pooledArray = pooledData;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        // 非池化：数据为托管 byte[]，GC 自动回收，本类不持有原生句柄。
        // 池化：归还 ArrayPool，幂等（二次 Dispose 为 no-op）。
        var arr = System.Threading.Interlocked.Exchange(ref _pooledArray, null);
        if (arr is not null)
            System.Buffers.ArrayPool<byte>.Shared.Return(arr);
    }
}
