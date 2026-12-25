namespace LingFan.Media.Abstractions;

/// <summary>只读 CPU 视频帧资源，提供像素、色彩和平面布局的借用视图。</summary>
/// <remarks>实现可以拥有资源，也可以是帧回调期间的只读借用；后者不持有源资源引用，不得跨回调保存。</remarks>
public interface ISoftwareFrameResource : IFrameResource
{
    /// <summary>CPU 像素数据，调用方不得通过原数组别名修改借用帧。</summary>
    ReadOnlyMemory<byte> ReadOnlyData { get; }

    /// <summary>色彩空间描述。</summary>
    VideoColorInfo? ColorInfo { get; }

    /// <summary>平面 0 的行字节数；0 表示紧凑布局。</summary>
    int Stride { get; }
}
