using LingFan.Media.Abstractions;

namespace LingFan.Media.UI.Maui.Platforms.Windows.Presenters;

/// <summary>
/// Win2D 渲染器工厂（Windows）。
/// </summary>
/// <remarks>
/// <para><b>为什么注册为普通 <see cref="IVideoRendererFactory"/> 而不是单例工厂</b>：
/// 本仓的工厂约定是「工厂单例持有 GPU 设备、每次 <c>Create</c> 产出独立渲染器实例」——
/// 设备是进程级资源，渲染器是控件级资源。Win2D 渲染器持有的资源
/// （待绘制槽、GPU 转换器、画布事件订阅）都是控件级的，必须每个 <see cref="VideoView"/> 一份。</para>
/// <para><b>不缓存实例</b>：与 <c>D3D11RendererFactory</c> 不同——那个缓存是因为它管着
/// SwapChain（窗口级），本工厂不持有任何原生资源，重复创建无成本。</para>
/// <para>AOT 兼容：sealed、无反射。</para>
/// </remarks>
public sealed class Win2DVideoRendererFactory : IVideoRendererFactory
{
    private readonly ILogger? _logger;
    private readonly IGpuDeviceContext? _gpuContext;

    /// <summary>
    /// 初始化 <see cref="Win2DVideoRendererFactory"/> 的新实例。
    /// </summary>
    /// <param name="logger">日志（可为 null）。</param>
    /// <param name="gpuContext">
    /// 共享 GPU 设备上下文（可为 null：宿主没有注册 GPU 设备时仍可用，但只能渲染软件帧）。
    /// </param>
    public Win2DVideoRendererFactory(ILogger? logger = null, IGpuDeviceContext? gpuContext = null)
    {
        _logger = logger;
        _gpuContext = gpuContext;
    }

    /// <inheritdoc/>
    public IVideoRenderer Create() => new Win2DVideoRenderer(_logger, _gpuContext);
}
