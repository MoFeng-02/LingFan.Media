<p align="center">
  <img src="logo/LingFan.png" alt="LingFan Media" width="220" />
</p>

# LingFan.Media（灵泛）

> 英文文档：[README.md](README.md)

**LingFan.Media（灵泛媒体）** 是 .NET 平台的跨平台媒体基础设施。它提供一套模块化、DI 友好、AOT 就绪的抽象层，把核心播放逻辑与具体引擎（解码器、解封装器、渲染器、音频输出）解耦，使这些组件可以按平台、许可或部署环境自由替换。

> **注：** 本库与传统媒体基础设施有出入与不同。一两句话解释不清，请参考源码。

> 状态：本库基于 **.NET 10** 活跃开发中。**Windows、Linux、Android** 均为已实测的支持目标——Windows 走 MediaFoundation / FFmpeg / LibVLC 后端；Linux 走 FFmpeg 后端（VAAPI 硬解 + Vulkan / OpenGL 渲染器，OpenAL 音频，已实测），LibVLC 后端在 Linux 已实现但尚未验证；Android 已真机实测（MediaCodec 硬解 + AHB 零拷贝上屏链路）；**macOS 已在 x86_64 虚拟机上验证 Mac Catalyst 链路**（Apple 后端 VideoToolbox 硬解 + Metal 渲染器零拷贝上屏 + CoreAudio 音频输出，MAUI 探针本地文件端到端播放）；**iOS 暂缓——缺真机设备，尚未运行验证**（见[平台与后端状态](#平台与后端状态)）。它尚不是一个功能完备、覆盖所有平台的媒体框架——但整体设计是为了在不破坏公开 API 的前提下逐步走到那里。**本地文件与网络源均已在 Windows 上端到端验证**：网络播放、Range 定位与播放中定位均对支持 `Accept-Ranges` 的 HTTP 源实测，每次都播到自然结束且零丢帧。

## 为什么再写一层媒体抽象

- **模块化，而非单体。** 后端、渲染器、音频输出都是经依赖注入注册的独立组件。新增或替换其中一个，不会触及核心代码。
- **DI 驱动的装配。** 你按需拼装出刚好需要的管线（`AddLingFanMedia().AddFFmpeg().AddD3D11Renderer().AddWasapiOutput()`），而不是引入一个固定的引擎。
- **AOT 就绪。** 代码库以 `net10.0` + `IsAotCompatible=true` 为目标，避免基于反射的激活与 `ComImport`，原生互操作走源生成的 P/Invoke（`[LibraryImport]`），因此可发布为 NativeAOT 二进制。
- **无头优先（headless-first）。** 同一条播放管线既可驱动服务端 / 离屏处理，也可驱动上屏渲染。视频帧经由唯一的帧通道投递：无头消费者订阅帧，UI 渲染器把帧呈现给平台合成器。
- **契约层保持纯净。** 上层只依赖 `Abstractions` 契约；具体的后端与渲染器通过注入引入，保留依赖倒置。

## 平台与后端状态

| 平台 | 状态 | 可用后端 |
| --- | --- | --- |
| **Windows** | 已支持（已实测） | MediaFoundation（原生、可硬件解码）、FFmpeg、LibVLC |
| **Linux** | 已支持（已实测：FFmpeg——VAAPI 硬解 + Vulkan / OpenGL 渲染器 + OpenAL 音频；LibVLC 后端待验证） | FFmpeg、LibVLC |
| **Android** | 已支持（真机实测：MediaCodec 硬解 + AHB 零拷贝上屏链路；OpenSL ES / AAudio 音频已实现） | MediaCodec、FFmpeg、LibVLC |
| **macOS** | 已支持 Mac Catalyst（在 x86_64 macOS 虚拟机上实测：Apple 后端（VideoToolbox 硬解 + AudioToolbox 解码）+ Metal 渲染器零拷贝上屏 + CoreAudio 音频输出；MAUI 探针本地文件端到端播放。原生 macOS 宿主、FFmpeg / LibVLC 后端与 Apple Silicon 尚未验证） | Apple、FFmpeg、LibVLC |
| **iOS** | 已实现，待真机验证（Apple 后端、Metal 渲染器、AVAudioEngine 音频；尚未在真机或模拟器运行） | Apple、FFmpeg、LibVLC |

所有后端共享同一套可插拔模型，因此无论选中哪个引擎，`IMediaPlayer` 的接口形态都一致。后端选择在运行时依据你注册的内容解析。

> 注：WebRTC / GStreamer 明确不在当前范围内。

## 当前成熟度

本库各能力的完成度并不一致。下表按能力逐一标明：是否已端到端验证、已实现但尚未运行时验证、正在验证、在路线图内，或明确不在范围。

**成熟度进程：** V1 Windows（已验证） → 多后端（已验证） → Linux（已验证：FFmpeg + VAAPI 硬解 + Vulkan 零拷贝 + OpenAL） → Android（真机验证） → macOS（x86_64 虚拟机验证 Mac Catalyst 链路：Apple 后端 + Metal 渲染器 + CoreAudio） → iOS（已实现，待真机验证）。WebRTC 与 GStreamer 不在范围内。

| 能力 | 状态 |
| --- | --- |
| 本地文件播放（Windows） | **已验证** |
| 本地文件播放（Linux） | **已验证** |
| D3D11 渲染器（Windows） | **已验证** |
| WASAPI 音频输出（Windows） | **已验证** |
| 无头帧投递（帧通道） | **已验证** |
| MediaFoundation 后端 | **已验证** |
| FFmpeg 后端 | **已验证** |
| LibVLC 后端（Windows） | **已验证** |
| LibVLC 后端（Linux） | 已实现，待验证 |
| GPU 零拷贝 —— FFmpeg 后端（Windows：D3D11、Vulkan） | **已验证** |
| GPU 零拷贝 —— FFmpeg 后端（Windows：OpenGL） | 已实现（同一导入路径） |
| GPU 零拷贝 —— MediaFoundation 后端（Windows：DXVA → DXGI 纹理 → D3D11 渲染器） | **已验证** |
| VAAPI 硬件解码（Linux，FFmpeg 后端） | **已验证** |
| GPU 零拷贝 —— FFmpeg 后端（Linux：Vulkan，VAAPI → dma_buf） | **已验证** |
| GPU 零拷贝 —— FFmpeg 后端（Linux：OpenGL） | **已验证** |
| Linux（FFmpeg + Vulkan / OpenGL + OpenAL；LibVLC 待验证） | **已验证**（本地文件端到端） |
| 本地播放（Android，真机：MediaCodec 硬解 + 上屏链路） | **已验证** |
| MediaCodec 硬件解码（Android，真机） | **已验证** |
| GPU 零拷贝 —— MediaCodec（Android：AHB → Skia GPU 采样） | **已验证**（真机） |
| OpenSL ES / AAudio 音频输出（Android） | 已实现 |
| Vulkan 渲染器（FFmpeg 零拷贝路径，Windows） | **已验证** |
| OpenGL 渲染器（FFmpeg 零拷贝路径，Windows） | 已实现 |
| 网络源（`NetworkMediaSource` + SSRF） | **已在 Windows 验证**（对支持 `Accept-Ranges` 的 HTTP 源，端到端） |
| 流式播放 + HTTP Range 播放中定位 | **已在 Windows 验证**（播到自然结束，零丢帧） |
| macOS（Mac Catalyst：Apple 后端 + Metal 渲染器 + CoreAudio 输出，MAUI 探针） | **已验证**（x86_64 macOS 虚拟机，本地文件端到端） |
| GPU 零拷贝 —— Apple 后端（VideoToolbox 硬解 → IOSurface → Metal 直接采样） | **已验证**（macOS x86_64 虚拟机，Mac Catalyst 探针） |
| CoreAudio 音频输出（macOS / Mac Catalyst） | **已验证**（Mac Catalyst 探针；原生 macOS 宿主未单独验证） |
| iOS（Apple 后端 + Metal 渲染器 + AVAudioEngine 输出） | 已实现，待真机验证（缺设备） |
| WebRTC / GStreamer | 不在范围 |

> 已验证的 Windows 路径在本地文件上实测了核心抽象、渲染、音频输出与无头帧投递。网络源也已在 Windows 上验证（含基于 DNS-pinning 的 SSRF 防护）：播放、Range 定位与播放中定位均对支持 `Accept-Ranges` 的 HTTP 源实测，每次都播到自然结束且零丢帧。

> **硬件解码说明：** 在 Windows 上，Media Foundation 在存在受支持的硬件解码器时走 DXVA 硬解；只要 D3D11 设备管理器在类型协商之前绑定到解码器，以 DXGI 纹理交付的解码帧就由渲染器直接导入上屏，不经过 CPU 回拷；解码器以系统内存交付的帧走 CPU 上传路径。FFmpeg 在受支持的 GPU 上经 D3D11VA 硬解（不支持时回落软解）。LibVLC 3.x 经回调 API 交付 CPU 像素。
>
> **正误（2026-12-01）。** 本 README 早期版本声称 Media Foundation “会把帧经由 CPU 内存交回（混合解码），且这是 MFT 的固有特性、并非本库缺陷”。**这个说法是错的。** 回拷 CPU 的原因是本库自己手写的 COM GUID/IID 常量有误、以及 `PROPVARIANT` 结构定义少了 8 字节，不是平台限制：DXGI 纹理查询用了错误的接口 ID，永远只能失败，于是把一条本来可用的零拷贝路径误读成了 MFT 的固有局限。**这属于参数级别的错误，不是平台能力问题。** 按 Windows SDK 头文件逐字节修正常量后，MF 后端在已验证的 DXGI 纹理路径上对每一帧都报 GPU 零拷贝。这段说明有意保留一段时间：把一件事定性为“平台限制”之前，应先用权威 SDK 数值核实。
>
> **GPU 零拷贝：** FFmpeg 后端把解码后的帧作为 GPU 纹理直接交由 D3D11 / Vulkan / OpenGL 渲染器导入上屏，不经过 CPU 回拷。该能力已在 Windows 验证，包含混合显卡场景——此时 Vulkan 物理设备会自动对齐到 D3D11 默认适配器，确保共享纹理在同一张 GPU 上被导入。Media Foundation 后端现在也走同一条路径——经 DXGI 纹理在解码器自己的 D3D11 设备上导入。LibVLC 3.x 通过回调 API 交付 CPU 像素，同样走 CPU 拷贝；LibVLC 的真·零拷贝需要 libvlc 4.0，目前尚未采用。
>
> **Linux 上的硬件解码与零拷贝：** FFmpeg 后端经 VAAPI 硬解（Intel iHD 实测），导出的 dma_buf 由 Vulkan 与 OpenGL 渲染器直接导入上屏（均已实测），8-bit（NV12）与 10-bit（P010）内容都走 GPU 零拷贝；渲染器与解码 GPU 的厂商对齐是自动的（跨厂商导入受限于 tiling 布局的厂商私有语义，不作支持）。导入被驱动拒绝时自动回落 CPU 传输，画面始终正确。导出前统一执行 `vaSyncSurface` 栅栏，确保外部消费读到完整帧。
>
> **Android 上的硬件解码与零拷贝：** MediaCodec 后端经 Surface/AHardwareBuffer 输出（含 c2 硬件解码器优先策略），解码内容经 GLES/EGL 桥接为 AHB，由 Skia GPU 渲染器同设备直接采样上屏——真机验证通过。跨厂商设备保留 ByteBuffer CPU 路径作为回落。音频经 OpenSL ES / AAudio 输出（已实现）。

### macOS 验证环境与范围

macOS 链路在 **x86_64 macOS 26.x 虚拟机**上完成端到端验证，工具链：

| 组件 | 版本 / 说明 |
| --- | --- |
| macOS | 26.x（x86_64 虚拟机） |
| Xcode | 26.6（含 iOS 26.5 SDK、Metal 工具链） |
| .NET SDK | 10.0.303 |
| 工作负载 | 与 .NET SDK 10.0.303 配套的 `maui-maccatalyst`、`maui-ios`（Apple SDK 26.5.10315、MAUI 10.0.20） |

说明：.NET 10.0.405 默认绑定的 Apple 工作负载（27.2）要求 Xcode 27.2，而 Xcode 27.x 仅支持 arm64；Intel 虚拟机上以 Xcode 26.6 搭配 .NET SDK 10.0.303 及其配套 Apple 工作负载构建。

**已验证**：`LingFan.Media.MauiProbe` 的 Mac Catalyst（`net10.0-maccatalyst`、`maccatalyst-x64`）目标在 macOS 本机原生编译通过，以 `MetalRendererFactory` 上屏；H.264 经 VideoToolbox 解码（优先硬件解码，必要时按下方说明自动回落软件解码），解码帧以 IOSurface 承载的 GPU 纹理直接由 Metal 采样（全部为 GPU 零拷贝帧，无 CPU 软拷贝）；音频经 CoreAudio（AudioUnit DefaultOutput）输出并参与主时钟同步；本地 MP4 播放到自然结束。

**未验证**：iOS 真机 / 模拟器运行、`.ipa` 打包与签名；原生 macOS 宿主（AppKit）的 MAUI 路径；Apple Silicon（arm64）；macOS 上的 FFmpeg / LibVLC 后端；网络源。

**已知问题（虚拟化 GPU 上的硬件解码）**：在 x86_64 测试虚拟机的虚拟化 GPU 上，VideoToolbox 硬件解码偶尔会输出亮度平面全为零的帧（只余色度残影），且只发生在解码输出的 IOSurface 被 Metal 当作纹理采样时；同样的链路改为 CPU 拷贝交付或 VideoToolbox 软件解码时均不出现。Apple 视频解码器因此会在交付硬件解码的 GPU 零拷贝帧之前抽检亮度平面：检出亮度全零的帧时将其丢弃而不显示，并重建不带硬件加速的 VideoToolbox 会话、从当前 GOP 的关键帧重放以恢复参考帧，本会话随后改用软件解码。发生切换的会话中 `IVideoDecoder.IsHardwareAccelerated` 报告 `false`，未出现空帧的会话保持硬件解码。该行为已在虚拟机上验证；真实 Apple GPU 上是否出现尚未验证。播放完成与音频输出不受影响。

## 验证设备

| 平台 | 设备 | CPU | 内存 | 显卡 |
| --- | --- | --- | --- | --- |
| Windows | Acer Nitro AN515-45 | AMD Ryzen 7 5800H（8 核 16 线程） | 16 GB | 集显 AMD Radeon Graphics；独显 NVIDIA GeForce RTX 3060 Laptop GPU |
| Linux | Balrog-T50(TI) | Intel Core i5-8300H（8 线程） | 8 GB | 集显 Intel UHD Graphics 630；独显 NVIDIA GeForce GTX 1050 Mobile |
| macOS | macOS 虚拟机（x86_64） | x86_64 虚拟 CPU | 8 GB | 虚拟化 GPU（支持 Metal）；虚拟音频输出 |

## 安装

LingFan.Media 由本仓库构建。生产库通过 `dotnet pack` 打包（Apache-2.0，第三方 LGPL 义务如 FFmpeg、LibVLC 见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)）。

按需引用所需项目，或在你的应用中消费产出的 NuGet 包。

## 快速开始

```csharp
using Microsoft.Extensions.DependencyInjection;
using LingFan.Media.Abstractions;        // IMediaPlayer, IMediaPlayerFactory, IMediaSource
using LingFan.Media.Extensions;          // AddLingFanMedia
using LingFan.Media.Backends.FFmpeg;     // AddFFmpeg
using LingFan.Media.Renderers.D3D11;     // AddD3D11Renderer
using LingFan.Media.Outputs.WASAPI;      // AddWasapiOutput
using LingFan.Media.Sources;             // FileMediaSource

// 1. 装配管线（后端 + 渲染器 + 音频输出）。
var services = new ServiceCollection();
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddD3D11Renderer()
        .AddWasapiOutput();
var provider = services.BuildServiceProvider();

// 2. 解析一个播放器。回退工厂会按注册情况自动选择可用后端。
var factory = provider.GetRequiredService<IMediaPlayerFactory>();
using var player = factory.Create();

// 3. 无头模式：订阅帧。（上屏渲染则改为挂载 UI 呈现器。）
player.VideoFrameAvailable += (VideoFrame frame) =>
{
    // 在回调内对帧做只读借用。
    // 不要 Dispose，也不要跨线程持有该引用。
};

// 4. 打开并播放。
await player.OpenAsync(new FileMediaSource(@"C:\videos\clip.mp4"));
await player.PlayAsync();

// 播放过程中的控制：
await player.PauseAsync();
await player.SeekAsync(TimeSpan.FromSeconds(30));

// 结束时：
await player.StopAsync();
await player.DisposeAsync();
```

### 显式选择后端

`AddMediaFoundation()`（Windows）、`AddFFmpeg()`、`AddVLCNative()` 会把各自的工厂注册进 DI 容器。当注册了多个后端时，运行时按注册顺序选择一个；若某后端无法处理该源，则回退到下一个。要强制指定某个后端，可使用接受显式后端组的 `IMediaPlayerFactory.Create(...)` 重载。

### 网络源

`NetworkMediaSource` 已实现，并内置基于 DNS-pinning 的 SSRF 防护：构造期拒绝私有/回环/链路本地/保留(CGNAT)地址，且连接时对解析出的 IP 做 pinning，使重定向后的 URL 无法落到内网地址。网络流的定位不是靠 seek 底层套接字，而是以 HTTP `Range` 请求重开连接完成；服务器忽略 Range（回 `200` 而非 `206`）会被识别并拒绝，避免播放位置被静默挪到错处。打开头（User-Agent、用户自定义头、Cookie）汇总在流契约上，供地址式打开的后端透传。**网络播放已在 Windows 上端到端验证**：播放、Range 定位与播放中定位均对支持 `Accept-Ranges` 的 HTTP 源实测，每次都播到自然结束且零丢帧。

## 架构简述

```
┌─────────────────────────────────────────────┐
│  Abstractions（契约：IMediaPlayer、          │
│  IMediaSource、IFrameChannel、帧模型）       │  ← 零外部引用
├─────────────────────────────────────────────┤
│  Core / Playback（编排、时钟、               │
│  帧路由、会话生命周期）                      │
├──────────────┬───────────────┬───────────────┤
│  Backends    │  Renderers    │  Audio Outputs │  ← 可插拔，DI 注册
│ (MF/FFmpeg/  │ (D3D11/      │  (WASAPI /     │
│  VLC)        │  Vulkan/GL)  │   headless)    │
└──────────────┴───────────────┴───────────────┘
```

- **帧路由统一**：每个解码出的视频帧都流经同一条帧通道。无头消费者通过 `VideoFrameAvailable` 事件借用帧；UI 渲染器把帧呈现给平台合成器。不存在第二条分歧投递路径。
- **会话隔离**：每个 `IMediaPlayer` 拥有独立的会话（时钟、缓冲、管线）。基础设施工厂为单例；会话按播放器各自创建。
- **处理模式**：`Mode = ProcessingMode.Fastest` 会关闭音视频同步与实时节流，用于批处理 / 离线场景（ML 推理、帧分析）；`RealTime` 为正常播放的默认模式。注意：库无内置编码器——`Fastest` 只是加快出帧，并非转码。

## 使用注意事项

- **异步 / 同步分界。** 含 I/O 的操作暴露异步签名（`OpenAsync`、`StopAsync`、`SeekAsync`）并接受 `CancellationToken`。纯内存态切换（`PlayAsync`、`PauseAsync`）是快速的同步 await，不接收令牌。优先使用 `await` 而非阻塞调用。
- **帧借用。** 在 `VideoFrameAvailable` / `AudioDataAvailable` 回调中你只能*读取*所给帧，并须同步拷贝所需数据；回调返回后切勿 `Dispose` 或持有该引用。
- **AOT 发布。** 由于本库 `IsAotCompatible`，宿主应用可发布为 NativeAOT。原生解码器库（如 FFmpeg / LibVLC）不随本项目发行包捆绑，由宿主应用自行部署至发布产物旁。
- **日志。** LingFan.Media 仅依赖 `Microsoft.Extensions.Logging.Abstractions`；具体 `ILoggerFactory` 由宿主应用提供。

## 许可证与合规

基于 **Apache License, Version 2.0** 授权——见 [LICENSE](LICENSE)。

灵泛媒体不含编解码实现：自有代码仅限函数绑定、管线编排、帧调度与容器结构解析。本仓库及 NuGet 包不分发任何第三方编解码源码与二进制；原生共享库（FFmpeg、LibVLC）由宿主应用部署并在运行时动态链接。本项目不授予第三方编解码专利（H.264/AVC、H.265/HEVC、AAC 等）的任何许可；评估并取得所需许可是集成方/分发方自身的责任。

可核查的构成清单、LGPL 义务与按分发情形划分的责任归类表见 [THIRD_PARTY_NOTICES.zh.md](THIRD_PARTY_NOTICES.zh.md)（[English](THIRD_PARTY_NOTICES.md)）。本摘要为事实披露，不构成法律意见。
