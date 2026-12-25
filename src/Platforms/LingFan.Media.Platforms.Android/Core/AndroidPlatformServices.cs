namespace LingFan.Media.Platforms.Android;

/// <summary>
/// Android 平台服务。
/// </summary>
/// <remarks>
/// <para>实际 Android 硬解由 MediaCodec 后端提供（AHardwareBuffer 零拷贝），不经本接口；
/// <see cref="SupportsHardwareDecode"/>/<see cref="SupportsGPUInterop"/> 为 true 表示该后端路径可用。</para>
/// <para><b>GPU 零拷贝路径</b>：
/// MediaCodec -> AHardwareBuffer -> VkImage -> VulkanRenderer -> Swapchain -> TextureView（SurfaceFlinger 合成）-> Display</para>
/// <para><b>异步策略</b>：全部同步——属性为纯读取，仅查询能力，无 I/O。
/// 不声明 <c>async</c>：方法体无 <c>await</c>，加了也只是伪异步。</para>
/// <para>AOT 兼容：sealed 类，无反射。</para>
/// </remarks>
public sealed class AndroidPlatformServices : IPlatformServices
{
    /// <inheritdoc/>
    public OSPlatform Platform => OSPlatform.Create("Android");

    /// <inheritdoc/>
    public bool SupportsHardwareDecode => true;

    /// <inheritdoc/>
    public bool SupportsGPUInterop => true;
}
