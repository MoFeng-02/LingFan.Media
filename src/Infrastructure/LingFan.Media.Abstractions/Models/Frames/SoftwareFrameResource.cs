using System.Buffers;

namespace LingFan.Media.Abstractions;

/// <summary>
/// CPU 内存帧资源。实现 <see cref="IFrameResource"/>。
/// </summary>
/// <remarks>
/// <para><b>为什么放在 Abstractions</b>：Backends.FFmpeg 只引用 Abstractions，而其 FFmpegVideoDecoder 在软件解码路径中必须创建 SoftwareFrameResource；放到 Renderers 模块会让 Backends 无法访问。</para>
/// <para><b>内存所有权</b>：<see cref="Data"/> 表示资源拥有该内存。FFmpeg 软解拷贝路径先由 av_frame_get_buffer 分配、拷贝进 <see cref="Memory{T}"/>，再 av_frame_free 释放原生帧；常规路径从 ArrayPool 租借/归还以减少 GC 压力（60fps 下每秒约 60 帧）；零拷贝路径下 <see cref="Data"/> 直接映射原生引用计数 buffer，生命周期由中立 <see cref="IDisposable"/> 所有者控制，本层不依赖任何后端类型。</para>
/// <para><see cref="Dispose"/> 归还 ArrayPool buffer 或释放零拷贝所有者（原生引用计数减一）。</para>
/// <para><b>AOT 兼容</b>：sealed 类，无反射，ArrayPool 为运行时内置 API。</para>
/// </remarks>
public sealed class SoftwareFrameResource : ISoftwareFrameResource, IShareableFrameResource
{
    // 私有有界池，不用 ArrayPool<byte>.Shared：Shared 归还后会囤积大 buffer 不还给 GC，大分辨率软解时进程内存随池无界增长。
    // maxArrayLength 覆盖最大单帧（8K BGRA32 约 132MB，留 256MB 余量）；maxArraysPerBucket 须覆盖在飞峰值（帧队列 + 解码器内部缓冲 + 渲染侧并发持有），过小则每次池空都直接分配大数组落到 LOH，高频分配触发 GC、抢占呈现线程导致掉帧。
    private static readonly ArrayPool<byte> _pool = ArrayPool<byte>.Create(
        maxArrayLength: 256 * 1024 * 1024,
        maxArraysPerBucket: 16);

    private byte[]? _rentedBuffer;
    private IDisposable? _dataOwner;
    private int _refCount = 1;
    private Action? _onLastRelease;

    /// <summary>当前引用计数（1=仅创建者；&gt;1=存在共享引用；0=已释放）。</summary>
    public int RefCount => System.Threading.Volatile.Read(ref _refCount);

    /// <inheritdoc/>
    public int Width { get; }

    /// <inheritdoc/>
    public int Height { get; }

    /// <inheritdoc/>
    public PixelFormat Format { get; }

    /// <summary>CPU 内存数据（拥有所有权，底层由 ArrayPool、外部或原生引用计数 buffer 提供）。</summary>
    public Memory<byte> Data { get; }

    /// <summary>CPU 内存数据的只读视图。借用回调应通过此属性读取像素。</summary>
    /// <remarks>读取请始终使用本属性；生产端与独立副本可经 <see cref="Data"/> 写入。</remarks>
    public ReadOnlyMemory<byte> ReadOnlyData => Data;

    /// <summary>
    /// 帧的色彩空间描述（可空；由解码器透传，渲染端据此选 YUV->RGB 矩阵，null 时用默认）。
    /// </summary>
    public VideoColorInfo? ColorInfo { get; internal set; }

    /// <summary>
    /// 平面 0 的行字节数（stride）。<c>0</c> 表示未指定——数据为紧凑布局（宽度 x 每像素字节数）；零拷贝路径传入原生 buffer 的实际 stride，可能因对齐填充大于紧凑行宽，渲染方须按行拷贝。
    /// </summary>
    public int Stride { get; set; }

    /// <inheritdoc/>
    public bool IsDisposed => System.Threading.Volatile.Read(ref _refCount) <= 0;

    /// <summary>
    /// 从 <see cref="ArrayPool{T}"/> 租借内存创建实例，减少 GC 压力。
    /// </summary>
    /// <param name="width">帧宽度（像素）。</param>
    /// <param name="height">帧高度（像素）。</param>
    /// <param name="format">像素格式。</param>
    /// <param name="dataLength">所需数据长度（字节）。实际租借的数组可能更长，但 <see cref="Data"/> 仅包含前 <paramref name="dataLength"/> 字节。</param>
    /// <remarks>
    /// 调用方通过 <see cref="Data"/>.<see cref="Memory{T}.Span"/> 写入数据；Dispose 时自动归还数组到 <see cref="ArrayPool{T}"/>。
    /// </remarks>
    public SoftwareFrameResource(int width, int height, PixelFormat format, int dataLength)
    {
        Width = width;
        Height = height;
        Format = format;
        _rentedBuffer = _pool.Rent(dataLength);
        Data = _rentedBuffer.AsMemory(0, dataLength);
    }

    /// <summary>
    /// 使用外部提供的 <see cref="Memory{T}"/> 创建实例（不租借 ArrayPool）。
    /// </summary>
    /// <param name="width">帧宽度（像素）。</param>
    /// <param name="height">帧高度（像素）。</param>
    /// <param name="format">像素格式。</param>
    /// <param name="data">外部提供的数据（调用方拥有所有权，Dispose 时不释放）。</param>
    public SoftwareFrameResource(int width, int height, PixelFormat format, Memory<byte> data)
    {
        Width = width;
        Height = height;
        Format = format;
        Data = data;
        // _rentedBuffer = null，Dispose 时不归还 ArrayPool
    }

    /// <summary>设置生产端色彩元数据，供解码器与独立副本写入；借用方经 <see cref="ISoftwareFrameResource.ColorInfo"/> 只读访问。</summary>
    /// <param name="colorInfo">色彩空间描述。</param>
    public void SetColorInfo(VideoColorInfo? colorInfo) => ColorInfo = colorInfo;

    /// <summary>
    /// 零拷贝构造：<paramref name="data"/> 直接映射原生引用计数 buffer，生命周期由 <paramref name="dataOwner"/> 控制。
    /// </summary>
    /// <param name="width">帧宽度（像素）。</param>
    /// <param name="height">帧高度（像素）。</param>
    /// <param name="format">像素格式。</param>
    /// <param name="data">映射原生内存的数据视图（不经拷贝）。</param>
    /// <param name="stride">平面 0 的行字节数（原生 buffer 实际 stride，可能含对齐填充）。</param>
    /// <param name="dataOwner">
    /// 原生内存所有者（中立 <see cref="IDisposable"/>，后端传入引用计数句柄）。Dispose 时释放该所有者，原生引用计数减一；所有者释放后不得再访问 <see cref="Data"/>。
    /// </param>
    public SoftwareFrameResource(int width, int height, PixelFormat format,
        Memory<byte> data, int stride, IDisposable dataOwner)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(stride);
        Width = width;
        Height = height;
        Format = format;
        Data = data;
        Stride = stride;
        _dataOwner = dataOwner ?? throw new ArgumentNullException(nameof(dataOwner));
    }

    /// <summary>增加一份共享引用（原子）。已释放返回 false。</summary>
    public bool TryRetain()
    {
        int cur;
        do
        {
            cur = System.Threading.Volatile.Read(ref _refCount);
            if (cur <= 0) return false;
        } while (System.Threading.Interlocked.CompareExchange(ref _refCount, cur + 1, cur) != cur);
        return true;
    }

    /// <summary>释放一份引用（原子）。归零时释放底层内存并触发最后释放续体。</summary>
    public bool Release()
    {
        int cur;
        do
        {
            cur = System.Threading.Volatile.Read(ref _refCount);
            if (cur <= 0) return false;
        } while (System.Threading.Interlocked.CompareExchange(ref _refCount, cur - 1, cur) != cur);
        if (cur - 1 == 0) ReleaseUnderlying();
        return true;
    }

    /// <summary>设置最后引用归零时的续体（帧池交叠挂起重回收接线用；归零释放底层后调用）。</summary>
    public void SetLastReleaseCallback(Action callback) => _onLastRelease = callback;

    private void ReleaseUnderlying()
    {
        if (_rentedBuffer != null)
        {
            _pool.Return(_rentedBuffer);
            _rentedBuffer = null;
        }
        if (_dataOwner != null)
        {
            _dataOwner.Dispose();
            _dataOwner = null;
        }
        _onLastRelease?.Invoke();
    }

    /// <summary>CPU memcpy 拷贝（保留格式/Stride/布局），产物为独立拥有的新资源。</summary>
    public bool TryCopy(out IFrameResource? copy)
    {
        if (IsDisposed) { copy = null; return false; }
        var dst = new SoftwareFrameResource(Width, Height, Format, Data.Length);
        Data.Span.CopyTo(dst.Data.Span);
        dst.Stride = Stride;
        dst.SetColorInfo(ColorInfo);
        copy = dst;
        return true;
    }

    /// <summary>释放创建者那份引用（等价 <see cref="Release"/>；归零才释放底层）。</summary>
    public void Dispose() => Release();

    /// <summary>创建只读借用视图，源资源仍由原帧负责释放。</summary>
    internal BorrowedSoftwareFrameResource CreateBorrowedView() => new(this);
}
