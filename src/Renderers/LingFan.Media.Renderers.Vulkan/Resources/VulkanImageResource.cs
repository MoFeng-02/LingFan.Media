namespace LingFan.Media.Renderers.Vulkan;

/// <summary>
/// Vulkan 图像帧资源。实现 <see cref="IFrameResource"/> 与 <see cref="IShareableFrameResource"/>。
/// </summary>
/// <remarks>
/// <para>封装 <c>VkImage</c> + <c>VkDeviceMemory</c>，是 GPU 零拷贝路径的现役交付载体
///（如 VAAPI/D3D11VA 硬解 -> Vulkan 外部内存导入，由 <c>VulkanGpuFrameProducer</c> 构造）。</para>
/// <para><b>资源所有权</b>：Vulkan 句柄无原生引用计数，托管原子计数是唯一寿命门——
/// 创建持有一份，TryRetain 加一、Release 减一，归零才 <c>vkDestroyImage</c> + <c>vkFreeMemory</c>。
/// 下游（AI 推理 / 特效 / 分析）可 Retain/Clone 跨回调零拷贝持有，最后一份释放才真正销毁。
/// <see cref="Dispose"/> 等价于释放创建者那份引用（幂等）。</para>
/// <para><b>寿命钉扎</b>：导入源若携带 LifetimeOwner（如 VAAPI 克隆帧钉住 VA surface），
/// 挂接在本资源寿命上，计数归零、Vulkan 资源销毁后一并释放，源缓冲方可回池。</para>
/// <para><b>异步策略</b>：<see cref="Dispose"/> 为同步（native 分类）——Vulkan 资源释放是同步原生调用，无 I/O await。</para>
/// <para>AOT 兼容：sealed 类，无反射、无 Silk.NET 运行期依赖（销毁走 <c>VulkanNative</c> 零反射绑定）。</para>
/// </remarks>
public sealed unsafe class VulkanImageResource : IFrameResource, IGpuTextureResource, IShareableFrameResource
{
    private readonly Device _device;
    private readonly Image _image;
    private readonly DeviceMemory _memory;
    private readonly ImageLayout _currentLayout;
    private readonly int _subresourceIndex;
    // GPU->CPU 回读桥（由生产者注入；Android Skia 合成路径经 staging buffer 回读上屏）。
    // null = 生产者未提供（Windows/Linux 导入路径），ReadbackToCpu 按零拷贝路径约定抛 NotSupported。
    private readonly Func<VulkanImageResource, GpuTextureReadback>? _readback;
    // 导入期寿命钉扎所有者（可空）：计数归零、Vulkan 资源销毁后释放，源缓冲方可回池。
    private readonly IDisposable? _lifetimeOwner;
    private int _refCount = 1;
    private Action? _onLastRelease;
    private bool _disposed;

    /// <summary>自报 GPU API：Vulkan。</summary>
    public GPUApiType ApiType => GPUApiType.Vulkan;

    /// <summary>
    /// 拷贝本帧资源：经回读桥产出 CPU 副本（BGRA32）。设备侧 vkCmdCopyImage blit 待 Linux/GPU 端点实装；
    /// 无回读桥时自报不支持。
    /// </summary>
    public bool TryCopy(out IFrameResource? copy)
    {
        copy = null;
        if (_disposed || _readback is null) return false;
        try
        {
            var rb = _readback(this);
            copy = new SoftwareFrameResource(rb.Width, rb.Height, PixelFormat.BGRA32, rb.Data, rb.Stride, rb);
            return true;
        }
        catch (Exception)
        {
            copy = null;
            return false;
        }
    }

    /// <inheritdoc/>
    public int Width { get; }

    /// <inheritdoc/>
    public int Height { get; }

    /// <inheritdoc/>
    public PixelFormat Format { get; }

    /// <summary>导入纹理的子资源 / 切片索引（D3D11 纹理数组时对应 <c>avFrame->data[1]</c>）。
    /// 呈现侧 <see cref="VulkanRenderer.BlitVulkanImageResource(VulkanImageResource, Image)"/> 据此选 <c>baseArrayLayer</c>。</summary>
    public int SubresourceIndex => _subresourceIndex;

    /// <summary>Vulkan 图像句柄。</summary>
    public Image Image => _image;

    /// <summary>Vulkan 设备内存句柄。</summary>
    public DeviceMemory Memory => _memory;

    /// <summary>
    /// 当前图像布局。生产者交付图像时应设置其交付时的布局；
    /// <see cref="VulkanRenderer"/> 在零拷贝 Present 时会将其转换到
    /// <c>TransferSrcOptimal</c> 再 blit/copy 到 SwapChain。默认 <c>TransferSrcOptimal</c>。
    /// </summary>
    public ImageLayout CurrentLayout => _currentLayout;

    /// <summary>
    /// 初始化 <see cref="VulkanImageResource"/> 的新实例。
    /// </summary>
    /// <param name="device">Vulkan 逻辑设备（共享，不由本类释放；销毁时经 <c>VulkanNative</c> 调用）。</param>
    /// <param name="image">VkImage 句柄。</param>
    /// <param name="memory">VkDeviceMemory 句柄。</param>
    /// <param name="width">图像宽度。</param>
    /// <param name="height">图像高度。</param>
    /// <param name="format">像素格式。</param>
    /// <param name="subresourceIndex">子资源 / 切片索引（D3D11 纹理数组时为数组索引）。</param>
    /// <param name="currentLayout">当前图像布局（交付时）。</param>
    /// <param name="readback">GPU->CPU 回读委托（由创建本资源的生产者注入，如 Android AHB 路径）；缺省 null。</param>
    /// <param name="lifetimeOwner">导入源寿命钉扎所有者（可空，所有权转移给本实例；计数归零释放时一并 Dispose）。</param>
    public VulkanImageResource(Device device, Image image, DeviceMemory memory, int width, int height, PixelFormat format, int subresourceIndex = 0, ImageLayout currentLayout = ImageLayout.TransferSrcOptimal, Func<VulkanImageResource, GpuTextureReadback>? readback = null, IDisposable? lifetimeOwner = null)
    {
        _device = device;
        _image = image;
        _memory = memory;
        Width = width;
        Height = height;
        Format = format;
        _subresourceIndex = subresourceIndex;
        _currentLayout = currentLayout;
        _readback = readback;
        _lifetimeOwner = lifetimeOwner;
    }

    /// <inheritdoc/>
    /// <remarks>VkImage 句柄（<c>Image.Handle</c>）作为中立原生纹理句柄，供渲染器零拷贝 Present（<see cref="VulkanRenderer.BlitVulkanImageResource(VulkanImageResource, Image)"/>）。</remarks>
    IntPtr IGpuTextureResource.NativeTextureHandle => _disposed ? IntPtr.Zero : (IntPtr)_image.Handle;

    /// <inheritdoc/>
    /// <remarks>返回导入时记录的切片索引（数组>1 的 D3D11VA 切片选择由此下发至 Blit 的 baseArrayLayer）。</remarks>
    int IGpuTextureResource.SubresourceIndex => _subresourceIndex;

    /// <inheritdoc/>
    /// <remarks>生产者注入回读委托时（Android AHB 路径）经 staging buffer 回读为紧凑 BGRA32；
    /// 未注入（Windows/Linux 导入路径）按零拷贝路径约定抛 <see cref="NotSupportedException"/>。</remarks>
    GpuTextureReadback IGpuTextureResource.ReadbackToCpu()
        => _readback is not null
            ? _readback(this)
            : throw new NotSupportedException(
                "Vulkan GPU 纹理 CPU 回读未接线（本资源由未提供回读上下文的生产者创建；零拷贝 Present 为支持路径）。");

    /// <summary>当前引用计数（1=仅创建者；&gt;1=存在共享引用；0=已释放）。</summary>
    public int RefCount => System.Threading.Volatile.Read(ref _refCount);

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

    /// <summary>释放一份引用（原子）。归零才销毁图像/内存并触发归零续体。</summary>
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

    /// <inheritdoc/>
    public void SetLastReleaseCallback(Action callback) => _onLastRelease = callback;

    /// <summary>
    /// 释放创建者那份引用（等价 <see cref="Release"/>；归零才销毁底层）。
    /// </summary>
    public void Dispose() => Release();

    /// <summary>
    /// 销毁 Vulkan 图像与设备内存，随后释放寿命钉扎所有者并触发归零续体。
    /// </summary>
    /// <remarks>
    /// 顺序固定：先销毁 VkImage/VkDeviceMemory（Vulkan 不再引用底层内存），再释放钉扎所有者
    /// （源缓冲此刻方可回池），最后调用续体（帧池交叠挂起的重回收接线）。
    /// 销毁发生在触发最后一次 Release 的线程上（与旧 Dispose 的线程语义一致）。
    /// </remarks>
    private void ReleaseUnderlying()
    {
        _disposed = true;

        if (_image.Handle != 0)
            VulkanNative.DestroyImage(_device, _image, null);

        if (_memory.Handle != 0)
            VulkanNative.FreeMemory(_device, _memory, null);

        _lifetimeOwner?.Dispose();
        _onLastRelease?.Invoke();
    }
}
