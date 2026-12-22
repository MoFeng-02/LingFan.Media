using Silk.NET.Vulkan;

namespace LingFan.Media.Renderers.Vulkan;

/// <summary>
/// 单个 Vulkan 图像布局的原子状态单元：保存最近一次已知布局，
/// 供记录布局转换的渲染线程写入、共享引用从其它线程读取。
/// </summary>
/// <remarks>
/// <para>布局以 <see cref="int"/> 存储，读取与写入均为原子操作；本类只维护托管侧状态，
/// 不录制命令缓冲，也不建立 GPU 执行依赖。</para>
/// <para>线程：读取可来自任意线程；写入由持有图像命令录制权的线程执行。</para>
/// </remarks>
internal sealed class ImageLayoutState
{
    private int _layout;

    /// <summary>以指定初始布局创建状态单元。</summary>
    /// <param name="initialLayout">图像交付时的初始布局。</param>
    internal ImageLayoutState(ImageLayout initialLayout) => _layout = (int)initialLayout;

    /// <summary>当前布局的原子快照。</summary>
    internal ImageLayout Current => (ImageLayout)System.Threading.Volatile.Read(ref _layout);

    /// <summary>把当前布局原子更新为 <paramref name="layout"/>。</summary>
    /// <param name="layout">已记录的命令执行完成后图像的布局。</param>
    internal void Set(ImageLayout layout) => System.Threading.Volatile.Write(ref _layout, (int)layout);
}
