---
title: Avalonia 集成
sources: ["src/UI/Avalonia/LingFan.Media.UI.Avalonia/LingFan.Media.UI.Avalonia.csproj", "src/UI/Avalonia/LingFan.Media.UI.Avalonia/Extensions/AvaloniaExtensions.cs", "src/UI/Avalonia/LingFan.Media.UI.Avalonia/Properties/XmlnsDefinitions.cs", "src/UI/Avalonia/LingFan.Media.UI.Avalonia/Controls/VideoView.cs", "src/UI/Avalonia/LingFan.Media.UI.Avalonia/Controls/VideoView.RendererChain.cs", "src/UI/Avalonia/LingFan.Media.UI.Avalonia/Controls/VideoView.PlayerBinding.cs", "src/UI/Avalonia/LingFan.Media.UI.Avalonia/Controls/MediaControl.cs", "src/UI/Avalonia/LingFan.Media.UI.Avalonia/Controls/AudioVisualizer.cs", "src/UI/Avalonia/LingFan.Media.UI.Avalonia/Assets/MediaControlStyles.axaml", "src/UI/Avalonia/LingFan.Media.UI.Avalonia/Interfaces/IAvaloniaRenderAware.cs", "src/UI/Avalonia/LingFan.Media.UI.Avalonia/Presenters/CompositionVideoRenderer.cs", "src/UI/Avalonia/LingFan.Media.UI.Avalonia/Presenters/SkiaGpuVideoRenderer.cs", "src/UI/Avalonia/LingFan.Media.UI.Avalonia/Presenters/SkiaVideoRenderer.cs", "src/UI/Avalonia/LingFan.Media.UI.Avalonia.Android/Interop/AndroidVulkanAppBuilderExtensions.cs", "src/UI/Avalonia/LingFan.Media.UI.Avalonia.Android/Vulkan/VulkanSharedDeviceBootstrap.cs"]
symbols: ["VideoView", "MediaControl", "AudioVisualizer", "ProgressBar", "TimeDisplay", "VolumeSlider", "SeekEventArgs", "IAvaloniaRenderAware", "IVideoRendererFactory", "IVideoRenderer", "IVideoPresenterFactory", "IHostSurfacePresenter", "ISharedGpuSurfaceSource", "ISharedGpuSurfaceSourceFactory", "IGpuDeviceContext", "IMediaPlayer", "MediaBuilder", "AspectRatioMode", "RenderHandleType", "IRenderTarget", "IRendererHealth", "CompositionVideoRenderer", "SkiaGpuVideoRenderer", "SkiaVideoRenderer", "IVulkanSharedDeviceProvider", "VulkanSharedDeviceBootstrap"]
lang: zh
---

# Avalonia 集成

`LingFan.Media.UI.Avalonia` 是可选呈现层：一个 `VideoView` 控件、若干配套控件，
以及把解码帧送上屏幕的渲染器工厂。核心库不感知 Avalonia——本包依赖核心，绝不反向。

配套包 `LingFan.Media.UI.Avalonia.Android` 承载 Android Vulkan 引导，见下文 Android 一节。

## 注册

三个注册方法都挂在 `MediaBuilder` 上：

| 调用 | 注册内容 |
| --- | --- |
| `AddAvaloniaControls()` | 目前为空注册——控件是普通 Avalonia 类型，样式由宿主合并。 |
| `AddSkiaPresenter()` | CPU 呈现器工厂与 `SkiaVideoRendererFactory`。 |
| `AddCompositionRenderer()` | 无空域 GPU 合成渲染器、同 device Skia GPU 渲染器，以及宿主表面呈现适配器。 |

```csharp
using LingFan.Media.Extensions;          // AddLingFanMedia
using LingFan.Media.UI.Avalonia;            // AddAvaloniaControls、AddSkiaPresenter、AddCompositionRenderer
using LingFan.Media.Renderers.D3D11;     // AddD3D11Renderer
using LingFan.Media.Backends.FFmpeg;     // AddFFmpeg
using LingFan.Media.Outputs.Wasapi;      // AddWasapiOutput

services.AddLingFanMedia()
        .AddFFmpeg()
        .AddD3D11Renderer()          // 发布共享 GPU 表面源
        .AddWasapiOutput()
        .AddAvaloniaControls()
        .AddCompositionRenderer()    // 需先有共享表面源
        .AddSkiaPresenter();         // CPU 回退，永远在链末
```

`AddCompositionRenderer()` 需要共享表面源工厂已存在——那正是 `AddD3D11Renderer()`
（或其它 GPU 后端）发布的东西。缺了它合成渲染器无法附加，控件回退到 Skia。

## 使用控件

```xml
<UserControl xmlns="https://github.com/avaloniaui"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             xmlns:media="https://github.com/MoFeng-02/LingFan.Media">
    <media:VideoView x:Name="Video" AspectRatioMode="Uniform" />
</UserControl>
```

本包把自己的 CLR 命名空间映射到该 URI，一条声明即可覆盖包内全部控件。
`using:LingFan.Media.UI.Avalonia` 与 `clr-namespace:` 写法继续可用——该映射是增量。

| 成员 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `Player` | `IMediaPlayer?` | `null` | 样式属性。 |
| `RendererType` | `Type?` | `null` | 按工厂类型名匹配，命中者置顶尝试。 |
| `AspectRatioMode` | `AspectRatioMode` | `Uniform` | 填充 / 信箱 / 裁剪。 |
| `Stretch` | `Stretch` | `Uniform` | Avalonia 拉伸模式。 |
| `IsLoading` | `bool` | `false` | 只读，随播放器状态变化。 |
| `Services` | `IServiceProvider?` | `null` | 普通 CLR 属性，不可绑定。 |
| `PlayerChanged` | 事件 | — | `Player` 变化时触发。 |
| `FrameRendered` | 事件 | — | 帧渲染完成后触发。 |
| `DisposePlayerAsync()` | `ValueTask` | — | 释放播放器与渲染器，可 await。 |

赋值 `Services` 让控件能解析已注册的渲染器工厂；播放器请在**打开之后**再绑定——
属性变更回调是同步 `void`，无法 await：

```csharp
Video.Services = provider;

var player = factory.Create();
await player.OpenAsync(new FileMediaSource("path/to/video.mp4"));
Video.Player = player;
await player.PlayAsync();
```

与 MAUI 控件不同，未赋值 `Services` 的 `VideoView` 不会黑屏：它直接兜底到内置
CPU 渲染器，保证视频必出。但注入容器仍是触达 GPU 路径的唯一方式。

## 配套控件

`MediaControl` 是模板化控件，封装播放/暂停、定位、音量、时间与全屏。
`AudioVisualizer`、`ProgressBar`、`TimeDisplay`、`VolumeSlider` 可单独使用。

这些都是模板化控件，而本包不会把样式合并进你的应用。需自行合并随包资源字典，
否则控件没有模板、什么都不渲染：

```xml
<Application.Styles>
    <FluentTheme />
    <StyleInclude Source="avares://LingFan.Media.UI.Avalonia/Assets/MediaControlStyles.axaml" />
</Application.Styles>
```

包内另有两个值转换器：`MediaStateToBrushConverter` 把播放器状态映射为画刷，
`TimeSpanToStringConverter` 格式化位置或时长。

## 渲染器回退链

控件按注册顺序取全部 `IVideoRendererFactory`，然后：

1. 把 Skia 工厂从列表中剔除，无论它注册在哪；
2. 若设置了 `RendererType`，把匹配的工厂前置；
3. 把 Skia 工厂追加到末尾，使 CPU 路径永远是最终兜底；
4. 逐个尝试 `Create()` + `Attach(this)`——任一异常即表示「该渲染器在此不可用」，试下一个。

实际含义：控件上报 `RenderHandleType.None`，且原生句柄返回控件自身而非 `IntPtr`，
因此需要窗口指针或交换链的渲染器在控件内永远无法附加。这是回退链在正常工作，不是故障。

能在控件内工作的两个 GPU 渲染器是：

- **`CompositionVideoRenderer`** —— 合成器导入共享 GPU 表面，并把它作为控件的子视觉合成。
  无独占窗口、无空域。其附加步骤很轻，表面导入在之后异步解析；导入失败会把渲染器
  标记为不健康，由控件重建链。
- **`SkiaGpuVideoRenderer`** —— 通过 Skia 绘制操作在同一 device 上采样共享表面。
  当合成器无法导入解码器产出的句柄类型时由它接手。

渲染器也可在运行期经 `IRendererHealth` 自报不健康；控件随后拉黑该工厂并在 UI 线程重建链。

## Android

`LingFan.Media.UI.Avalonia.Android` 让合成器与视频管线共用同一个 Vulkan 设备，
零拷贝路径正是建立在此之上。

在应用构建器上调用引导，且须在 Avalonia 初始化之前：

```csharp
AppBuilder.Configure<App>()
          .UseAndroid()
          .UseLingFanMediaAndroidVulkan()
          .UseSkia();
```

该调用创建共享 Vulkan 实例与设备，经自定义共享设备选项交给合成器，
并把 Android 渲染模式设为 Vulkan 优先、EGL 与软件在后。

注册共享设备 provider 与渲染器，然后在渲染器创建任何东西之前把同一个设备交给工厂：

```csharp
services.AddSingleton<IVulkanSharedDeviceProvider>(VulkanSharedDeviceBootstrap.Instance);

services.AddLingFanMedia()
        .AddMediaCodec(o => o.EnableHardwareZeroCopy = true)
        .AddVulkanRenderer()
        .AddAAudioOutput()
        .AddAvaloniaControls()
        .AddCompositionRenderer()
        .AddSkiaPresenter();

var provider = services.BuildServiceProvider();

// 必须在渲染器首次使用之前执行，否则工厂会抛异常。
var shared = provider.GetRequiredService<IVulkanSharedDeviceProvider>().GetSharedDevice();
provider.GetRequiredService<VulkanRendererFactory>()
        .UseExternalDevice(shared.InstanceHandle, shared.PhysicalDeviceHandle,
                           shared.DeviceHandle, shared.GraphicsQueueFamilyIndex);
```

在没有可用 Vulkan 实现的设备上，创建共享设备可能失败——它会抛异常而非静默降级。
若要保住 EGL 与软件回落，请自行包裹该引导调用。共享适配器未实现设备丢失恢复；
硬件缓冲扩展缺失时零拷贝路径不可用。

## 排错

| 症状 | 排查点 |
| --- | --- |
| 视频在播但无画面 | 只有播放器与渲染器都已就绪，帧才会到达控件；此前到达的帧会被跳过并记告警。 |
| 配套控件什么都不渲染 | 未把随包资源字典合并进应用样式。 |
| GPU 路径从未启用 | 未赋值 `Services`，控件用了内置 CPU 渲染器。 |
| 合成器无法导入解码表面 | 合成器上报的句柄类型不覆盖解码器产出的类型。Android 上通常意味着应用跑在 EGL 渲染后端而非 Vulkan。 |
| GPU 渲染器停摆或从不绘制 | 绘制回调停止产帧时，渲染循环诊断会记一条停摆标记。 |
| 视频被不透明背景遮住 | 合成路径作为子视觉绘制；控件后面的不透明父容器会挡住它。保持容器背景透明。 |

本层没有环境变量开关。诊断依靠日志前缀——控件用 `VIDEOVIEW` 前缀，
GPU 呈现器用 `SKIA-GPU`（含停摆标记），CPU 转换路径用 `SKIA-CONVERT`。

## 相关页面

- [架构总览](/zh/guide/architecture) —— 帧路由与会话隔离。
- [平台支持](/zh/guide/platforms) —— 各平台支持矩阵。
- [异步与同步纪律](/zh/guide/async-sync) —— 为什么播放器属性必须在打开后赋值。
- [MAUI 集成](/zh/guide/maui) —— 另一个 UI 宿主包。
