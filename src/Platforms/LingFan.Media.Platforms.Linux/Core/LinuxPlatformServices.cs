namespace LingFan.Media.Platforms.Linux;

/// <summary>
/// Linux 平台服务。
/// </summary>
/// <remarks>
/// <para>实际 Linux 硬解由 FFmpeg VAAPI 路径提供（dma_buf 导出，见 <c>VaApiExtensions</c>），不经本接口；
/// <see cref="SupportsHardwareDecode"/>/<see cref="SupportsGPUInterop"/> 为 true 表示该后端路径可用。</para>
/// <para><b>GPU 零拷贝路径</b>：
/// VAAPI -> VkImage -> VulkanRenderer -> Swapchain -> Wayland subsurface -> Display
/// VAAPI -> GLTexture -> OpenGLRenderer -> GLX/EGL -> Display</para>
/// <para><b>异步策略</b>：全部同步——属性为纯读取，仅查询能力，无 I/O。
/// 不声明 <c>async</c>：方法体无 <c>await</c>，加了也只是伪异步。</para>
/// <para>AOT 兼容：sealed 类，无反射。</para>
/// </remarks>
public sealed class LinuxPlatformServices : IPlatformServices
{
    /// <inheritdoc/>
    public OSPlatform Platform => OSPlatform.Linux;

    /// <inheritdoc/>
    public bool SupportsHardwareDecode => true;

    /// <inheritdoc/>
    public bool SupportsGPUInterop => true;
}
