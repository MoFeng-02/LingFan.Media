---
title: MAUI 集成
sources: ["src/UI/Maui/LingFan.Media.UI.Maui/LingFan.Media.UI.Maui.csproj", "src/UI/Maui/LingFan.Media.UI.Maui/Extensions/MauiAppBuilderExtensions.cs", "src/UI/Maui/LingFan.Media.UI.Maui/Properties/XmlnsDefinitions.cs", "src/UI/Maui/LingFan.Media.UI.Maui/Controls/VideoView.cs", "src/UI/Maui/LingFan.Media.UI.Maui/Controls/VideoView.RendererChain.cs", "src/UI/Maui/LingFan.Media.UI.Maui/Controls/VideoView.Surface.cs", "src/UI/Maui/LingFan.Media.UI.Maui/Handlers/VideoViewHandler.cs", "src/UI/Maui/LingFan.Media.UI.Maui/Interfaces/IMauiRenderSurface.cs", "src/UI/Maui/LingFan.Media.UI.Maui/Platforms/Windows/MauiVideoPlatformView.cs", "src/UI/Maui/LingFan.Media.UI.Maui/Platforms/Windows/Presenters/Win2DVideoRenderer.cs", "src/UI/Maui/LingFan.Media.UI.Maui/Platforms/Windows/Presenters/Win2DVideoRenderer.Present.cs", "src/UI/Maui/LingFan.Media.UI.Maui/Platforms/Windows/Presenters/Win2DVideoRenderer.Gpu.cs", "src/UI/Maui/LingFan.Media.UI.Maui/Platforms/Android/MauiVideoPlatformView.cs", "src/UI/Maui/LingFan.Media.UI.Maui/Apple/MauiVideoPlatformView.cs", "src/UI/Maui/LingFan.Media.UI.Maui/Apple/VideoViewHandler.Apple.cs", "src/Renderers/LingFan.Media.Renderers.Metal/Extensions/MetalExtensions.cs", "src/Backends/LingFan.Media.Backends.Apple/AppleExtensions.cs", "src/Backends/LingFan.Media.Backends.Apple/AppleOptions.cs", "src/Outputs/LingFan.Media.Outputs.CoreAudio/CoreAudioExtensions.cs", "src/Outputs/LingFan.Media.Outputs.AvAudioEngine/AvAudioEngineExtensions.cs"]
symbols: ["VideoView", "VideoViewHandler", "IMauiRenderSurface", "MauiXaml", "Win2DVideoRenderer", "Win2DVideoRendererFactory", "OpenGLESRenderer", "OpenGLESRendererFactory", "IVideoRendererFactory", "IVideoRenderer", "IGpuDeviceContext", "IGpuTextureResource", "SoftwareFrameResource", "IMediaPlayer", "MediaBuilder", "AspectRatioMode", "RenderHandleType", "IRenderTarget", "IRendererHealth", "GPUApiType", "MetalRenderer", "MetalRendererFactory", "AppleOptions", "EnableVideoToolboxZeroCopy"]
lang: zh
---

# MAUI 集成

`LingFan.Media.UI.Maui` 把视频控件放进 .NET MAUI 应用。控件渲染到自己的绘制面上，
不创建子窗口、不在页面上挖孔——任何 XAML 元素都可以叠在视频上方或下方。

已实现四个平台目标：**Windows**（Win2D 画布通道）、**Android**（原生窗口通道），
以及 **iOS / Mac Catalyst**（Metal 表面通道）。
其余目标平台在 `AddMauiVideoRenderer()` 处抛 `PlatformNotSupportedException`，
而不是注册一个什么也不做的工厂。

## 注册

注册分两步，两步都必须做：

| 调用 | 挂在 | 作用 |
| --- | --- | --- |
| `UseLingFanMediaVideo()` | `MauiAppBuilder` | 注册 `VideoView` 的 handler。 |
| `AddMauiVideoRenderer()` | `MediaBuilder` | 注册平台渲染器工厂。 |

```csharp
using LingFan.Media.Extensions;          // AddLingFanMedia
using LingFan.Media.UI.Maui;                // UseLingFanMediaVideo、AddMauiVideoRenderer
using LingFan.Media.Renderers.D3D11;     // AddD3D11Renderer
using LingFan.Media.Backends.FFmpeg;     // AddFFmpeg
using LingFan.Media.Outputs.Wasapi;      // AddWasapiOutput

public static MauiApp CreateMauiApp()
{
    var builder = MauiApp.CreateBuilder();
    builder.UseMauiApp<App>()
           .UseLingFanMediaVideo();       // 1. handler

    builder.Services.AddLingFanMedia()
            .AddFFmpeg()
            .AddD3D11Renderer()           // 2. 共享 GPU 设备（Windows 零拷贝）
            .AddMauiVideoRenderer()       // 3. 平台渲染器
            .AddWasapiOutput();

    return builder.Build();
}
```

Windows 上顺序有意义：`AddD3D11Renderer()` 发布共享的 `IGpuDeviceContext`——即解码器
产出纹理所用的同一个 `ID3D11Device`；`AddMauiVideoRenderer()` 建渲染器时读取它。
缺了它控件仍能播放，但只能画软件帧，硬解帧会被跳过并记日志。

Android 上解码器是 MediaCodec，音频输出也不同。请显式要求硬件缓冲帧——
开关关闭时解码器交付系统内存帧，由渲染器上传：

```csharp
builder.Services.AddLingFanMedia()
        .AddMediaCodec(o => o.EnableHardwareZeroCopy = true)
        .AddMauiVideoRenderer()
        .AddOpenSlesOutput();
```

在 iOS 与 Mac Catalyst 上，Apple 后端提供 AVAssetReader 解封装与
VideoToolbox / AudioConverter 解码。`AddMauiVideoRenderer()` 一并注册 Metal 渲染器、
IOSurface 零拷贝生产者与设备上下文，宿主无需再单独调用 `AddMetalRenderer()`：

```csharp
builder.Services.AddLingFanMedia()
        .AddApple()
        .AddMauiVideoRenderer()
        .AddCoreAudioOutput();      // Mac Catalyst；iOS 用 AddAvAudioEngineOutput()
```

硬件零拷贝默认开启（`AppleOptions` 上的 `EnableVideoToolboxZeroCopy`）：
解码帧以 IOSurface 承载的 GPU 纹理交付，由 Metal 渲染器直接采样；软件帧作为回退。
音频输出在 iOS 用 `AddAvAudioEngineOutput()`（RemoteIO AudioUnit），
在 Mac Catalyst 用 `AddCoreAudioOutput()`（DefaultOutput AudioUnit）。

## 注入服务容器

`VideoView` 从 DI 解析渲染器，而 MAUI 不会自动把服务容器交给它。需要在页面构造时赋值：

```csharp
public MainPage(IServiceProvider services)
{
    MauiXaml.Init();            // 须在 InitializeComponent 之前，见下文
    InitializeComponent();
    Video.Services = services;
}
```

`Services` 从未赋值时，控件记一条告警、视频不会上屏。它不会回退到某个隐式渲染器——
「谁在渲染」不可判定比没有画面更糟。

`MauiXaml.Init()` 是 XAML 编译器在经自定义命名空间架构解析类型时要求的代码引用：
缺了它编译器找不到定义该类型的程序集。它同时让控件类型对裁剪器保持静态可达。

## 使用控件

```xml
<ContentPage xmlns="http://schemas.microsoft.com/dotnet/2021/maui"
             xmlns:x="http://schemas.microsoft.com/winfx/2009/xaml"
             xmlns:media="https://github.com/MoFeng-02/LingFan.Media">
    <media:VideoView x:Name="Video" AspectRatioMode="Uniform" />
</ContentPage>
```

本包把自己的 CLR 命名空间映射到该 URI。
`clr-namespace:LingFan.Media.UI.Maui;assembly=LingFan.Media.UI.Maui` 写法继续可用——该映射是增量。

| 成员 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `Player` | `IMediaPlayer?` | `null` | 可绑定属性。 |
| `RendererType` | `Type?` | `null` | 按工厂类型名匹配，命中者置顶尝试。 |
| `AspectRatioMode` | `AspectRatioMode` | `Uniform` | 填充 / 信箱 / 裁剪。 |
| `IsLoading` | `bool` | `false` | 只读，随播放器状态变化。 |
| `Services` | `IServiceProvider?` | `null` | 普通 CLR 属性，不可绑定。 |
| `ActiveRendererFactory` | `Type?` | — | 只读，当前生效的工厂。诊断用。 |
| `PlayerChanged` | 事件 | — | `Player` 变化时触发。 |
| `DisposeMedia()` | 方法 | — | 同步释放播放器与渲染器。 |

请在播放器**打开之后**再绑定。属性变更回调是同步 `void`，无法 await：

```csharp
var player = factory.Create();
await player.OpenAsync(new FileMediaSource("path/to/video.mp4"));
Video.Player = player;
await player.PlayAsync();
```

控件重写了 `MeasureOverride` 并把 `HeightRequest` 默认设为 240：无内容的 `View`
默认测量高度为零，会让平台画布拿到零尺寸而永不绘制。

## 帧如何上屏

控件订阅的是无头消费者使用的同一条帧通道，不存在第二条投递路径：`PresentFrame`
把帧交给当前渲染器，由渲染器决定如何上屏。

| | Windows | Android | iOS / Mac Catalyst |
| --- | --- | --- | --- |
| 平台表面 | Win2D `CanvasControl` | `TextureView` | 以 `CAMetalLayer` 为后备图层的 `UIView` |
| 上报的句柄类型 | `RenderHandleType.None` | `RenderHandleType.Pointer` | `RenderHandleType.Surface` |
| 渲染器 | `Win2DVideoRenderer` | `OpenGLESRenderer` | `MetalRenderer` |

**Windows。** 渲染器把由解码器自身 D3D11 设备构建的 `CanvasDevice` 交给控件画布。
硬解帧（D3D11 NV12）先经 `VideoProcessorBlt` 在 GPU 内转成 BGRA，再不经 CPU 回读包成
画布位图，在画布绘制回调里绘制。诚实的边界是：零 CPU 拷贝，两次 GPU 内操作。
软件帧必须从 CPU 内存上传到 GPU——这一次拷贝物理上不可避免。

渲染目标是由合成器管理的位图表面，不是子窗口也不是交换链面板，这正是叠加内容可行的原因。

**Android。** 平台视图把 `TextureView` 的原生窗口交给 OpenGL ES 渲染器，由它在其上建
EGL 窗口表面。硬件缓冲帧经 `eglCreateImageKHR` 导入后在着色器里直接采样；软件帧走
着色器路径并带一次 CPU 上传。资源是普通 GPU 纹理的帧会被 `NotSupportedException`
拒绝——GLES 侧没有这类直通路径。

Android 上的硬件零拷贝要求解码器产出硬件缓冲帧，该能力在 MediaCodec 后端是显式开启的
（`EnableHardwareZeroCopy`）。不开启时帧留在系统内存，由渲染器上传。

**iOS / Mac Catalyst。** 平台视图是以 `CAMetalLayer` 为后备图层的 `UIView`，
把该图层的原生指针作为 `RenderHandleType.Surface` 上报。Metal 渲染器在 Attach 时
设置 drawable 尺寸，在着色器里直接采样由 IOSurface 导入的 GPU 纹理帧，并每帧经
`CAMetalLayer` 呈现。`AddApple()` 注册 AVAssetReader 解封装与 VideoToolbox /
AudioConverter 解码器；`EnableVideoToolboxZeroCopy` 默认开启，让解码帧以 IOSurface
承载的 GPU 纹理交付而不是 CPU 拷贝，软件帧路径作为回退。音频输出在 iOS 是
`AddAvAudioEngineOutput()`（RemoteIO AudioUnit），在 Mac Catalyst 是
`AddCoreAudioOutput()`（DefaultOutput AudioUnit）。

## 渲染器回退链

控件按注册顺序取全部 `IVideoRendererFactory`，逐个尝试 `Create()` + `Attach(this)`。
任一环节抛异常即表示「该渲染器在此宿主不可用」，继续试下一个。注册顺序即优先级。

Windows 上的实际含义：需要窗口指针的渲染器无法附加，因为控件上报
`RenderHandleType.None`，且原生句柄返回控件自身而非 `IntPtr`。为交换链注册的渲染器
在这里永远选不上——这不是缺陷，而是回退链在正常工作。接受该表面的是 MAUI 专属的
Win2D 渲染器。

渲染器也可在运行期经 `IRendererHealth` 自报不健康。控件随后拉黑该工厂并在 UI 线程
重建链，设备丢失不会留下一幅死画面。

把 `RendererType` 设为工厂类型名的片段可把某个渲染器置顶；留 `null` 则保持注册顺序。

## 排错

| 症状 | 排查点 |
| --- | --- |
| 有声音无画面 | `Services` 未赋值；或全部工厂失败、控件记了错误。看 `ActiveRendererFactory`——为 `null` 说明没有渲染器附加。 |
| 只出现软件帧、硬解帧被跳过 | 未注册 `AddD3D11Renderer()`，共享设备没到渲染器。渲染器会记「宿主未提供共享 D3D11 设备」。 |
| 帧率约为一半 | 待绘制槽只有一个。UI 线程绘制慢于管线投递时，新帧被丢弃而非排队。对比渲染器的 `PresentedFrames` 与 `DroppedFrames`。 |
| Android 像素已写入但画面全黑 | 平台视图必须在每次缓冲交换后请求重绘。 |
| Android 无零拷贝 | MediaCodec 后端未被要求产出硬件缓冲帧。 |
| 找不到渲染器日志 | Win2D 渲染器是用工厂的 logger 构造的，因此其日志类别是 `Win2DVideoRendererFactory`。 |

设 `LINGFAN_GLES_DIAG=1` 可让 OpenGL ES 路径在前几帧回读中心像素，
用于区分「画成黑」与「画对但没上屏」。

## 相关页面

- [架构总览](/zh/guide/architecture) —— 帧路由与会话隔离。
- [平台支持](/zh/guide/platforms) —— 各平台支持矩阵。
- [异步与同步纪律](/zh/guide/async-sync) —— 为什么播放器属性必须在打开后赋值。
- [Avalonia 集成](/zh/guide/avalonia) —— 另一个 UI 宿主包。
