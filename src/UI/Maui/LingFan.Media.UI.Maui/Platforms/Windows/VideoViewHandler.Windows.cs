using Microsoft.Maui.Handlers;

namespace LingFan.Media.UI.Maui;

// VideoViewHandler 的 Windows 职责段（部分类，按平台拆分，编译期只在本 TFM 编入）。
// 命名空间必须与 Handlers/VideoViewHandler.cs 一致——partial 类型不能跨命名空间合并。
// 平台视图的创建参数（共享 GPU 设备上下文）只有 Windows 需要，故落在这里而非共享骨架。
public sealed partial class VideoViewHandler
{
    private partial MauiVideoPlatformView CreatePlatformViewCore()
    {
        var services = VirtualView.Services;
        var gpuContext = services?.GetService<IGpuDeviceContext>();
        var logger = services?.GetService<ILogger<VideoViewHandler>>();
        return new MauiVideoPlatformView(gpuContext, logger);
    }

    private partial void ReleasePlatformResources(MauiVideoPlatformView platformView)
    {
        // Win2D 自建的 CanvasDevice 必须显式释放：它挂着 D3D11 设备与 D2D 设备上下文，
        // 不释放会在反复进出页面时累积（GC 不保证在原生侧析构前跑完终结器）。
        platformView.ReleaseDevice();
    }
}
