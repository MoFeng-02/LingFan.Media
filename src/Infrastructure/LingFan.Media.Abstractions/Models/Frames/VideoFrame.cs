namespace LingFan.Media.Abstractions;

/// <summary>
/// 视频帧。实现 <see cref="IDisposableFrame"/>，级联释放 <see cref="Resource"/>。
/// </summary>
/// <remarks>
/// <para>帧所有权转移语义：Decoder -> FrameQueue -> Renderer。</para>
/// <para>Dispose 时必须级联释放 IFrameResource（GPU 纹理/CPU 内存），防止资源泄漏。</para>
/// <para>属性使用 internal set，<see cref="Reset"/> 方法供解码器复用帧实例（帧池化）。</para>
/// </remarks>
public class VideoFrame : IDisposableFrame
{
    /// <summary>帧宽度（像素）。</summary>
    public int Width { get; internal set; }

    /// <summary>帧高度（像素）。</summary>
    public int Height { get; internal set; }

    /// <summary>像素格式。</summary>
    public PixelFormat Format { get; internal set; }

    /// <summary>帧资源（<see cref="SoftwareFrameResource"/>=CPU 内存，或 GPU 纹理=零拷贝句柄）。</summary>
    /// <remarks>
    /// 可为 null（池中未填充的空壳），<see cref="Reset"/> 填充实际资源。
    /// 消费方通过 pattern matching 访问，null 不会导致 NRE。
    /// </remarks>
    public IFrameResource? Resource { get; internal set; }

    /// <summary>显示时间戳（PTS）。由解码器和视频处理器在拥有帧时写入。</summary>
    public TimeSpan Timestamp { get; internal set; }

    /// <summary>帧持续时间。由解码器和视频处理器在拥有帧时写入。</summary>
    public TimeSpan Duration { get; internal set; }

    /// <summary>是否关键帧。</summary>
    public bool KeyFrame { get; internal set; }

    /// <summary>帧的色彩空间描述（可空；渲染端据此选 YUV->RGB 矩阵，null 时用默认矩阵，见 <see cref="VideoColorInfo"/>）。</summary>
    public VideoColorInfo? ColorInfo { get; set; }

    /// <summary>显示旋转（度，0/90/180/270）。由容器元数据（如 MP4 tkhd 旋转矩阵）给出，
    /// 解码器输出像素本身不旋转——渲染端须按此角度旋转呈现（90/270 度 时显示宽高互换）。</summary>
    public int RotationDegrees { get; internal set; }

    /// <inheritdoc/>
    public bool IsDisposed { get; private set; }

    /// <summary>访问模式（默认 OwnedTransfer；TryRetain/TryClone 后置 SharedReference）。</summary>
    public FrameAccessMode AccessMode { get; internal set; } = FrameAccessMode.OwnedTransfer;

    /// <summary>随帧一并释放的原生所有权（可空）。</summary>
    /// <remarks>零拷贝场景下用于钉住解码器切片等原生引用直到帧释放；与 <see cref="Resource"/> 一并级联释放。</remarks>
    public IDisposable? DataOwner { get; internal set; }

    /// <summary>增加一份资源引用（原子），并把本帧标记为共享引用。资源不可共享或已释放返回 false。</summary>
    /// <remarks>本方法就地改写当前帧包装的 <see cref="AccessMode"/>；该包装可能被多播共享，
    /// 改写对所有持有同一包装的订阅方可见。需要独立传递/释放的消费方应改用 <see cref="TryClone"/>。</remarks>
    public bool TryRetain()
    {
        if (Resource is IShareableFrameResource s && s.TryRetain())
        {
            AccessMode = FrameAccessMode.SharedReference;
            return true;
        }
        return false;
    }

    /// <summary>释放一份资源引用。资源不可共享返回 false。</summary>
    public bool Release()
    {
        if (Resource is IShareableFrameResource s) return s.Release();
        return false;
    }

    /// <summary>克隆一帧共享同一资源（隐含一份引用）；产物不从池租借、元数据值拷贝。不可共享返回 false。</summary>
    /// <remarks>
    /// 带外部原生钉扎（<see cref="DataOwner"/> 非 null，如 MF GPU-import 的 DXVA 切片保活）时返回 false：
    /// 钉扎非引用计数可共享，克隆无法继承其寿命，产出克隆会让克隆体活过钉扎、采样到被覆写的内存。
    /// 需要独立副本时用 <see cref="TryCopy"/>（深拷贝不依赖钉扎）；就地共享用 <see cref="TryRetain"/>（同一包装仍持钉扎）。
    /// </remarks>
    public bool TryClone(out VideoFrame? clone)
    {
        if (DataOwner != null)
        {
            clone = null;
            return false;
        }

        if (Resource is IShareableFrameResource s && s.TryRetain())
        {
            clone = new VideoFrame(Width, Height, Format, Resource, Timestamp, Duration, KeyFrame, ColorInfo, RotationDegrees)
            {
                AccessMode = FrameAccessMode.SharedReference
            };
            return true;
        }
        clone = null;
        return false;
    }

    /// <summary>拷贝一帧（委托资源层 TryCopy，零分支）；产物独立拥有。资源不支持拷贝返回 false。</summary>
    /// <remarks>
    /// 资源层允许回读副本改变像素格式（如 GPU 帧回读为 BGRA32 CPU 副本），产物帧外壳的
    /// 宽高与像素格式随产物资源如实自报，不沿用原帧的 GPU 格式，保证外壳与资源一致。
    /// </remarks>
    public bool TryCopy(out VideoFrame? copy)
    {
        if (Resource != null && Resource.TryCopy(out var res) && res != null)
        {
            copy = new VideoFrame(res.Width, res.Height, res.Format, res, Timestamp, Duration, KeyFrame, ColorInfo, RotationDegrees);
            return true;
        }
        copy = null;
        return false;
    }

    /// <summary>
    /// 初始化 <see cref="VideoFrame"/> 的新实例。
    /// </summary>
    /// <param name="width">帧宽度（像素）。</param>
    /// <param name="height">帧高度（像素）。</param>
    /// <param name="format">像素格式。</param>
    /// <param name="resource">帧资源（CPU 内存或 GPU 纹理）。</param>
    /// <param name="timestamp">显示时间戳（PTS）。</param>
    /// <param name="duration">帧持续时间。</param>
    /// <param name="keyFrame">是否关键帧。</param>
    /// <param name="colorInfo">色彩空间描述（可空）。</param>
    /// <param name="rotationDegrees">显示旋转角度（0/90/180/270）。</param>
    /// <param name="dataOwner">随帧释放的原生所有权（可空）。</param>
    public VideoFrame(int width, int height, PixelFormat format, IFrameResource resource,
        TimeSpan timestamp, TimeSpan duration, bool keyFrame, VideoColorInfo? colorInfo = null,
        int rotationDegrees = 0, IDisposable? dataOwner = null)
    {
        Width = width;
        Height = height;
        Format = format;
        Resource = resource;
        Timestamp = timestamp;
        Duration = duration;
        KeyFrame = keyFrame;
        ColorInfo = colorInfo;
        RotationDegrees = rotationDegrees;
        DataOwner = dataOwner;
    }

    /// <summary>
    /// 无参构造函数（供 FramePool 工厂创建空壳）。
    /// </summary>
    /// <remarks>仅供帧对象池使用。调用方须通过 <see cref="Reset"/> 填充实际数据。</remarks>
    public VideoFrame()
    {
        Width = 0;
        Height = 0;
        Format = PixelFormat.YUV420P;
        Resource = null;
        Timestamp = TimeSpan.Zero;
        Duration = TimeSpan.Zero;
        KeyFrame = false;
    }

    /// <summary>借用视图构造：复制元数据但不取得底层资源所有权。</summary>
    /// <param name="source">借用来源帧。</param>
    private protected VideoFrame(VideoFrame source)
    {
        Width = source.Width;
        Height = source.Height;
        Format = source.Format;
        Resource = source.Resource is SoftwareFrameResource software
            ? software.CreateBorrowedView()
            : source.Resource;
        Timestamp = source.Timestamp;
        Duration = source.Duration;
        KeyFrame = source.KeyFrame;
        ColorInfo = source.ColorInfo;
        RotationDegrees = source.RotationDegrees;
        DataOwner = null;
    }

    /// <summary>
    /// 重置帧状态，供 FramePool 复用。
    /// 释放旧 Resource，设置新属性值，重置 IsDisposed。
    /// </summary>
    /// <param name="width">帧宽度。</param>
    /// <param name="height">帧高度。</param>
    /// <param name="format">像素格式。</param>
    /// <param name="resource">帧资源。</param>
    /// <param name="timestamp">显示时间戳。</param>
    /// <param name="duration">帧持续时间。</param>
    /// <param name="keyFrame">是否关键帧。</param>
    /// <param name="colorInfo">色彩空间描述（可空）。</param>
    /// <param name="rotationDegrees">显示旋转角度（0/90/180/270）。</param>
    /// <param name="dataOwner">随帧释放的原生所有权（可空）。</param>
    public void Reset(int width, int height, PixelFormat format, IFrameResource? resource,
        TimeSpan timestamp, TimeSpan duration, bool keyFrame, VideoColorInfo? colorInfo = null,
        int rotationDegrees = 0, IDisposable? dataOwner = null)
    {
        ThrowIfBorrowedMutation();
        // 释放旧 Resource（安全：SoftwareFrameResource.Dispose 检查 _disposed）
        Resource?.Dispose();
        DataOwner?.Dispose();

        Width = width;
        Height = height;
        Format = format;
        Resource = resource;
        Timestamp = timestamp;
        Duration = duration;
        KeyFrame = keyFrame;
        ColorInfo = colorInfo;
        RotationDegrees = rotationDegrees;
        DataOwner = dataOwner;
        AccessMode = FrameAccessMode.OwnedTransfer;
        IsDisposed = false;
    }

    /// <summary>
    /// 释放帧资源，级联释放 <see cref="Resource"/>。
    /// </summary>
    public virtual void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        Resource?.Dispose();
        DataOwner?.Dispose();
    }

    /// <summary>禁止借用视图经池化接口改变元数据或底层资源所有权。</summary>
    private protected virtual void ThrowIfBorrowedMutation()
    {
    }

    /// <summary>创建元数据独立、资源只读借用的帧壳。借用壳不拥有底层资源。</summary>
    /// <returns>供帧通道分发使用的独立元数据视图。</returns>
    internal VideoFrame CreateBorrowedView() => new BorrowedVideoFrame(this);

    private sealed class BorrowedVideoFrame : VideoFrame
    {
        public BorrowedVideoFrame(VideoFrame source) : base(source)
        {
        }

        public override void Dispose()
        {
            if (IsDisposed) return;
            IsDisposed = true;
            // CPU 借用拥有独立像素副本；GPU 资源仅借用，所有权仍归源帧或显式克隆。
            if (Resource is ISoftwareFrameResource software)
                software.Dispose();
        }

        private protected override void ThrowIfBorrowedMutation()
            => throw new NotSupportedException("借用帧不能通过 Reset 改变元数据或资源所有权。");
    }
}
