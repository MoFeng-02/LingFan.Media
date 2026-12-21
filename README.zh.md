<p align="center">
  <img src="./logo/LingFan.icon.png" width="120" alt="LingFan.Media" />
</p>

<h1 align="center">LingFan.Media</h1>

<p align="center">
  <strong>灵泛 · .NET 10 跨平台媒体基础设施</strong><br />
  <code>net10.0</code> · <code>NativeAOT</code> · <code>[LibraryImport]</code> · GPU 零拷贝 · <code>Apache-2.0</code>
</p>

<p align="center">
  <a href="https://www.nuget.org/packages/LingFan.Media.Abstractions"><img src="https://img.shields.io/nuget/v/LingFan.Media.Abstractions?style=flat-square&label=NuGet&color=C8372D" alt="NuGet" /></a>
  <a href="https://github.com/MoFeng-02/LingFan.Media/releases"><img src="https://img.shields.io/github/v/release/MoFeng-02/LingFan.Media?style=flat-square&label=Release&color=1F2937" alt="Release" /></a>
  <a href="https://www.nuget.org/packages/LingFan.Media.Abstractions"><img src="https://img.shields.io/nuget/dt/LingFan.Media.Abstractions?style=flat-square&label=Downloads&color=1F2937" alt="Downloads" /></a>
  <a href="https://mofeng-02.github.io/LingFan.Media/zh/"><img src="https://img.shields.io/badge/Docs-%E4%B8%AD%E6%96%87%20%C2%B7%20EN-1F2937?style=flat-square" alt="Docs" /></a>
</p>

<p align="center">中文 · <a href="/README.md">English</a></p>

> **状态**：基于 .NET 10 活跃开发，公开 API 仍在演进。版本由 tag 驱动发布，当前版本以徽章与 [Releases](https://github.com/MoFeng-02/LingFan.Media/releases) 为准。

> **UI 宿主集成**：Avalonia、AwAUI 与 .NET MAUI 的控件、呈现器与探针位于独立的 [LingFan.Media.UI](https://github.com/MoFeng-02/LingFan.Media.UI) 仓库。

## 不是传统媒体库

传统媒体库想做的是一台开箱即用的播放框架：自带合成器、特效链、转码、封装写入、编码器，再配一套播放器控件。LingFan.Media 不做这些。

它只做一件事：**把解码出来的帧，变成一份跨平台统一的契约，并让它在 GPU 上零拷贝地流到屏幕。** 合成、特效、转码、封装全部在下游，由使用方在帧边界上自己处理。

|                           | 传统媒体库               | LingFan.Media                                      |
| ------------------------- | ------------------------ | -------------------------------------------------- |
| 定位                      | 开箱即用的播放框架       | 帧边界上的基础设施                                 |
| 合成 / 特效 / 转码 / 封装 | 库内自带                 | 下游处理，库内没有                                 |
| 编码器                    | 通常内置                 | 没有                                               |
| 引擎                      | 绑定一个，换起来伤筋动骨 | 后端、渲染器、音频输出各自 DI 注册，换一个改一行   |
| UI                        | 自带播放器控件           | 不绑定 UI 框架，上屏最后一步在宿主手里             |
| 帧                        | 内部结构，外部难复用     | 唯一帧通道，渲染器与无头消费者是同一条路上的订阅者 |

**集中边界，不集中处理。**

## 帧的边界

1. 解码器把帧交出来；
2. 所有帧长成同一个样子（统一帧契约）；
3. 帧在 GPU 之间零拷贝地搬运（互操作胶水）；
4. 渲染器把帧交给宿主的合成器（渲染抽象）。

```text
video   IMediaSource → IMediaDemuxer → IVideoDecoder → IFrameChannel → IVideoRenderer / IFrameSink
audio   IMediaSource → IMediaDemuxer → IAudioDecoder → IAudioOutput
```

- **视频只有一条路。** 每一帧都流经同一个帧通道：上屏渲染器是它的一个订阅者，无头消费者是另一个。没有第二条分叉的投递路径。
- **音频故意不走这条通道。** 音频是主时钟，由设备节奏推着走；视频是对着这只钟校准的。这个不对称是设计，不是省事。
- **帧是借来的。** 订阅者只能在回调里只读借用，同步拷走需要的数据；回调返回后不得 `Dispose`，也不得跨线程持有引用。

## 快速开始

```bash
dotnet add package LingFan.Media.Extensions
dotnet add package LingFan.Media.Backends.FFmpeg
dotnet add package LingFan.Media.Renderers.D3D11
dotnet add package LingFan.Media.Outputs.Wasapi
dotnet add package LingFan.Media.Sources
```

```csharp
using Microsoft.Extensions.DependencyInjection;
using LingFan.Media.Abstractions;        // IMediaPlayer, IMediaPlayerFactory, VideoFrame
using LingFan.Media.Extensions;          // AddLingFanMedia
using LingFan.Media.Backends.FFmpeg;     // AddFFmpeg
using LingFan.Media.Renderers.D3D11;     // AddD3D11Renderer
using LingFan.Media.Outputs.Wasapi;      // AddWasapiOutput
using LingFan.Media.Sources;             // FileMediaSource

// 1. 装配管线：核心 + 后端 + 渲染器 + 音频输出。
var services = new ServiceCollection();
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddD3D11Renderer()
        .AddWasapiOutput();
var provider = services.BuildServiceProvider();

// 2. 解析一个播放器（回退工厂按注册顺序挑可用后端）。
var factory = provider.GetRequiredService<IMediaPlayerFactory>();
await using var player = factory.Create();

// 3. 无头消费：订阅帧。上屏渲染则是挂一个 UI 呈现器，走的是同一条通道。
player.VideoFrameAvailable += (VideoFrame frame) =>
{
    // 只读借用：回调内同步拷贝所需数据，不要 Dispose，不要持有引用。
};

// 4. 打开并播放。
await player.OpenAsync(new FileMediaSource("path/to/video.mp4"));
await player.PlayAsync();

await player.SeekAsync(TimeSpan.FromSeconds(30));
await player.StopAsync();
```

换个后端，只改一行：

```csharp
services.AddLingFanMedia()
        .AddMediaFoundation()   // 换成 AddFFmpeg() / AddVLCNative() / AddMediaCodec() / AddOpenHarmony()
        .AddD3D11Renderer()
        .AddWasapiOutput();
```

注册多个后端时，工厂按注册顺序尝试，并记住某个（容器, 编码）组合上一次是谁成功的，下次直接命中。要强制指定后端，用接受显式后端组的 `IMediaPlayerFactory.Create(...)` 重载。

## 平台与后端

| 平台                             | 解码后端                                                   | 渲染                                           | 音频输出                  | GPU 零拷贝路径                                                | 状态                                 |
| -------------------------------- | ---------------------------------------------------------- | ---------------------------------------------- | ------------------------- | ------------------------------------------------------------- | ------------------------------------ |
| **Windows**                      | Media Foundation、FFmpeg、LibVLC                           | D3D11、Vulkan、OpenGL                          | WASAPI                    | D3D11VA / DXVA → DXGI 纹理 → 渲染器直接导入（含 10-bit P010） | 已验证                               |
| **Linux**                        | FFmpeg（VAAPI 硬解）、LibVLC（已实现待验证）               | Vulkan、OpenGL                                 | OpenAL                    | VAAPI → dma-buf → Vulkan（NV12 / P010）                       | 已验证                               |
| **Android**                      | MediaCodec（`c2` 硬解优先）                                | Skia GPU（经 GLES / EGL 桥）                   | OpenSL ES、AAudio         | Surface → AHardwareBuffer → 同设备直接采样                    | 真机已验证                           |
| **macOS**                        | Apple（VideoToolbox / AudioToolbox）                       | Metal                                          | CoreAudio                 | VideoToolbox → IOSurface → Metal 直接采样                     | 已验证（Mac Catalyst、原生 macOS，x86_64 虚拟机） |
| **iOS**                          | Apple                                                      | Metal                                          | AVAudioEngine / AudioUnit | VideoToolbox → IOSurface → Metal                              | iOS 模拟器已验证（x86_64）；真机硬解待验证 |
| **OpenHarmony / HarmonyOS NEXT** | OpenHarmony（AVSource / AVDemuxer + AVCodec，Buffer 模式） | 宿主探针（ArkTS XComponent + GLES，CPU 位图） | OHAudio                   | 未做：当前交付 CPU 软件帧                                     | 模拟器已跑通解码与上屏，真机未验证   |

- **零拷贝的定义**：帧从解码器出来到上屏，全程是 GPU 资源，不经系统内存往返。导入被驱动拒绝时自动回落 CPU 传输——CPU 回退慢是可以接受的代价，「GPU 没被用上」才不可接受。
- **GPU 自动同厂商对齐**：混合显卡场景下 Vulkan 物理设备对齐到 D3D11 默认适配器。跨厂商导入受制于 tiling 布局的厂商私有语义，不做尝试。
- **LibVLC 3.x 没有零拷贝**：它的回调 API 只交付 CPU 像素；真零拷贝要等 libvlc 4.0。
- **Apple 链路已在 x86_64 macOS 虚拟机上验证 Mac Catalyst、原生 macOS 宿主与 iOS 模拟器**：原生 macOS 的 AwAUI（Metal → IOSurface）与 Avalonia（Composition + MTLSharedEvent 时间线信号量）均已跑通；iOS 模拟器上 AwAUI 走 Metal → IOSurface 零拷贝，Avalonia 12 当前 iOS 后端不提供 ICompositionGpuInterop，回退 Skia CPU 呈现。Apple Silicon 与 iOS 真机硬解仍未验证；macOS 上的 FFmpeg / LibVLC 也未验证。
- **鸿蒙目前只有模拟器结论**：HarmonyOS 模拟器（x86_64，API 26）上解码与上屏已经跑通，但模拟器不注册任何硬件编解码组件，硬解与零拷贝无法在上面验证，只能等真机；真机上的沙箱 seccomp 拦截仍需验证。即便命中硬件解码器，当前交付的仍是 Buffer 模式的 CPU 软件帧。
- **鸿蒙必须显式注册**：NativeAOT 产物的 RID 是 `linux-musl-*`，操作系统自动探测认不出鸿蒙，宿主要显式 `AddOpenHarmony()`。运行时只用官方 .NET SDK 的 NativeAOT 加 NDK 交叉链接，不依赖第三方运行时移植。
- **WebRTC 与 GStreamer 明确不在范围内。**

## 包地图

按需引用，没有必须装的全家桶：

| 层         | 包                                                                                                                        | 装它是为了                                         |
| ---------- | ------------------------------------------------------------------------------------------------------------------------- | -------------------------------------------------- |
| 契约       | `Abstractions`                                                                                                            | 纯接口与模型，零实现、零外部引用                   |
| 核心       | `Core` · `Playback` · `Video` · `Audio` · `Formats` · `Formats.MP4` · `Sources` · `Consumers` · `Composition` · `Interop` | 时钟、缓冲、帧路由、会话、媒体源与解封装、无头消费 |
| 装配       | `Extensions`                                                                                                              | 组合根 `AddLingFanMedia()` 与后端回退工厂          |
| 后端       | `Backends.FFmpeg` · `MediaFoundation` · `VLCNative` · `MediaCodec` · `Apple` · `OpenHarmony`                              | 解封装 + 解码                                      |
| 渲染       | `Renderers.D3D11` · `Vulkan` · `OpenGL` · `OpenGLES` · `Metal`                                                            | 把帧交给平台合成器                                 |
| 音频输出   | `Outputs.Wasapi` · `OpenAL` · `AAudio` · `OpenSles` · `OHAudio` · `CoreAudio` · `AvAudioEngine` · `AppleAudioUnit`         | 把 PCM 推到设备                                    |
| GPU 互操作 | `GPUShare.D3D11` · `EGL` · `Vulkan` · `Android` · `Apple`                                                                 | 共享表面与设备对齐，只做互操作                     |
| 平台       | `Platforms` · `Platforms.Windows` · `Platforms.Linux` · `Platforms.MacOS` · `Platforms.IOS` · `Platforms.Android` · `Platforms.OpenHarmony` | 运行时平台检测与各操作系统平台服务实现             |
| 呈现器     | `Presenters.Shared` · `Presenters.D3D11` · `Presenters.OpenGL` · `Presenters.Vulkan` · `Presenters.Metal` | 宿主侧呈现辅助                                     |

依赖方向单向向下：`Abstractions ← Interop / GPUShare ← Backends / Renderers / Outputs / Sources / Formats ← Core / Playback / Consumers`。UI 宿主集成（Avalonia、AwAUI、MAUI）位于独立的 [LingFan.Media.UI](https://github.com/MoFeng-02/LingFan.Media.UI) 仓库，依赖这些包，绝不反向。

## 使用须知

- **异步与同步分界是硬的。** `OpenAsync` / `SeekAsync` / `DisposeAsync` 是真异步并接受 `CancellationToken`；`PlayAsync` / `PauseAsync` 是纯内存状态转换；`Present` / `Submit` / 解码热路径必须保持同步。异步外观下禁止 `.Wait()` / `.Result`。
- **`StopAsync` 不等线程。** 它只是一个 O(1) 的取消信号；线程 join 发生在 `DisposeAsync`（带超时）。优先 `await player.DisposeAsync()`，同步 `Dispose()` 只是不漏资源的兜底。
- **网络源自带 SSRF 防护。** `NetworkMediaSource` 在构造期拒绝私有 / 回环 / 链路本地 / 保留地址，并对解析出的 IP 做钉扎，重定向无法落到内网；定位靠 HTTP `Range` 重开连接，服务器忽略 Range（回 `200` 而非 `206`）会被识别并拒绝。
- **原生库自行部署。** FFmpeg（`avcodec` / `avformat` / `avutil` / `swscale` 等）、LibVLC（`libvlc` / `libvlccore`）、Linux 下的 `libva` / `libdrm` 需随应用发布产物一同部署。
- **日志只依赖抽象。** 本库只引用 `Microsoft.Extensions.Logging.Abstractions`，具体 `ILoggerFactory` 由宿主提供。

## 文档

- [快速开始](https://mofeng-02.github.io/LingFan.Media/zh/guide/getting-started) · [架构总览](https://mofeng-02.github.io/LingFan.Media/zh/guide/architecture) · [设计哲学](https://mofeng-02.github.io/LingFan.Media/zh/guide/design-philosophy)
- [异步与同步纪律](https://mofeng-02.github.io/LingFan.Media/zh/guide/async-sync) · [平台支持](https://mofeng-02.github.io/LingFan.Media/zh/guide/platforms) · [解码后端](https://mofeng-02.github.io/LingFan.Media/zh/guide/backends)
- [Linux 部署](https://mofeng-02.github.io/LingFan.Media/zh/guide/linux) · [UI 宿主：LingFan.Media.UI](https://github.com/MoFeng-02/LingFan.Media.UI)
- [API 参考](https://mofeng-02.github.io/LingFan.Media/zh/api/)（由源码 `///` 注释生成）

## 许可证与合规

自有代码基于 **Apache License 2.0** 授权——见 [LICENSE](https://github.com/MoFeng-02/LingFan.Media/blob/main/LICENSE)。

本库不含编解码实现：自有代码仅限函数绑定、管线编排、帧调度与容器结构解析。FFmpeg 与 LibVLC 为 LGPL 2.1+，仅通过动态链接使用且可由使用者替换。可核查的构成清单、LGPL 义务与按分发情形划分的责任归类见 [THIRD_PARTY_NOTICES.zh.md](https://github.com/MoFeng-02/LingFan.Media/blob/main/THIRD_PARTY_NOTICES.zh.md)（[English](https://github.com/MoFeng-02/LingFan.Media/blob/main/THIRD_PARTY_NOTICES.md)）。本摘要为事实披露，不构成法律意见。
