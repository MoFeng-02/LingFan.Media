<p align="center">
  <img src="logo/LingFan.png" alt="LingFan Media" width="220" />
</p>

# LingFan.Media（灵泛）

> 英文文档：[README.md](README.md)

**LingFan.Media（灵泛媒体）** 是 .NET 平台的跨平台媒体基础设施（独立项目，非灵泛引擎子模块/衍生）。它提供一套模块化、DI 友好、AOT 就绪的抽象层，把核心播放逻辑与具体引擎（解码器、解封装器、渲染器、音频输出）解耦，使这些组件可以按平台或部署环境自由替换。

> 状态：本库基于 **.NET 10** 活跃开发中。**Windows、Linux、Android** 均为已实测的支持目标——Windows 走 MediaFoundation / FFmpeg / LibVLC 后端；Linux 走 FFmpeg 后端（VAAPI 硬解 + Vulkan / OpenGL 渲染器，OpenAL 音频，已实测），LibVLC 后端在 Linux 已实现但尚未验证；Android 已真机实测（MediaCodec 硬解 + AHB 零拷贝上屏链路）；**macOS / iOS 暂缓——缺设备，暂时无法实现与测试，请等待**（见[平台与后端状态](#平台与后端状态)）。它尚不是一个功能完备、覆盖所有平台的媒体框架——但整体设计是为了在不破坏公开 API 的前提下逐步走到那里。**本地文件与网络源均已在 Windows 上端到端验证**：网络播放、Range 定位与播放中定位均对支持 `Accept-Ranges` 的 HTTP 源实测，每次都播到自然结束且零丢帧。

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
| **macOS / iOS** | **暂缓——缺设备，暂时无法实现与测试，请等待**（Metal 渲染器、AVAudioEngine / AudioUnit 音频等已部分实现，待有设备后继续） | FFmpeg、LibVLC |

所有后端共享同一套可插拔模型，因此无论选中哪个引擎，`IMediaPlayer` 的接口形态都一致。后端选择在运行时依据你注册的内容解析。

> 注：WebRTC / GStreamer 明确不在当前范围内。

## 当前成熟度

本库各能力的完成度并不一致。下表按能力逐一标明：是否已端到端验证、已实现但尚未运行时验证、正在验证、在路线图内，或明确不在范围。

**成熟度进程：** V1 Windows（已验证） → 多后端（已验证） → Linux（已验证：FFmpeg + VAAPI 硬解 + Vulkan 零拷贝 + OpenAL） → Android（真机验证） → macOS / iOS（暂缓：缺设备，请等待）。WebRTC 与 GStreamer 不在范围内。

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
| GPU 零拷贝 —— FFmpeg 后端（Linux：OpenGL） | 已实现；Mesa 对单平面 tiling 导入的支持面有限，不支持时自动回落 CPU 上传（画面正确） |
| Linux（FFmpeg + Vulkan / OpenGL + OpenAL；LibVLC 待验证） | **已验证**（本地文件端到端） |
| 本地播放（Android，真机：MediaCodec 硬解 + 上屏链路） | **已验证** |
| MediaCodec 硬件解码（Android，真机） | **已验证** |
| GPU 零拷贝 —— MediaCodec（Android：AHB → Skia GPU 采样） | **已验证**（真机） |
| OpenSL ES / AAudio 音频输出（Android） | 已实现 |
| Vulkan 渲染器（FFmpeg 零拷贝路径，Windows） | **已验证** |
| OpenGL 渲染器（FFmpeg 零拷贝路径，Windows） | 已实现 |
| 网络源（`NetworkMediaSource` + SSRF） | **已在 Windows 验证**（对支持 `Accept-Ranges` 的 HTTP 源，端到端） |
| 流式播放 + HTTP Range 播放中定位 | **已在 Windows 验证**（播到自然结束，零丢帧） |
| macOS / iOS | **暂缓（缺设备）**——Metal 渲染器、AVAudioEngine / AudioUnit 音频等已部分实现，待有设备后继续实现与测试 |
| WebRTC / GStreamer | 不在范围 |

> 已验证的 Windows 路径在本地文件上实测了核心抽象、渲染、音频输出与无头帧投递。网络源也已在 Windows 上验证（含基于 DNS-pinning 的 SSRF 防护）：播放、Range 定位与播放中定位均对支持 `Accept-Ranges` 的 HTTP 源实测，每次都播到自然结束且零丢帧。

> **硬件解码说明：** 在 Windows 上，Media Foundation 走 DXVA 硬解；只要 D3D11 设备管理器在类型协商之前绑定到解码器，就会把解码帧作为 DXGI 纹理直接交给渲染器导入上屏，不经过 CPU 回拷。FFmpeg 与 LibVLC 后端同样在 GPU 上解码。
>
> **正误（2026-12-01）。** 本 README 早期版本声称 Media Foundation “会把帧经由 CPU 内存交回（混合解码），且这是 MFT 的固有特性、并非本库缺陷”。**这个说法是错的。** 回拷 CPU 的原因是本库自己手写的 COM GUID/IID 常量有误、以及 `PROPVARIANT` 结构定义少了 8 字节，不是平台限制：DXGI 纹理查询用了错误的接口 ID，永远只能失败，于是把一条本来可用的零拷贝路径误读成了 MFT 的固有局限。**这属于参数级别的错误，不是平台能力问题。** 按 Windows SDK 头文件逐字节修正常量后，MF 后端对每一帧都报 GPU 零拷贝。这段说明有意保留一段时间：把一件事定性为“平台限制”之前，应先用权威 SDK 数值核实。
>
> **GPU 零拷贝：** FFmpeg 后端把解码后的帧作为 GPU 纹理直接交由 D3D11 / Vulkan / OpenGL 渲染器导入上屏，不经过 CPU 回拷。该能力已在 Windows 验证，包含混合显卡场景——此时 Vulkan 物理设备会自动对齐到 D3D11 默认适配器，确保共享纹理在同一张 GPU 上被导入。Media Foundation 后端现在也走同一条路径——经 DXGI 纹理在解码器自己的 D3D11 设备上导入。LibVLC 3.x 通过回调 API 交付 CPU 像素，同样走 CPU 拷贝；LibVLC 的真·零拷贝需要 libvlc 4.0，目前尚未采用。
>
> **Linux 上的硬件解码与零拷贝：** FFmpeg 后端经 VAAPI 硬解（Intel iHD 实测），导出的 dma_buf 由 Vulkan 渲染器直接导入上屏（已实测）；渲染器与解码 GPU 的厂商对齐是自动的（跨厂商导入受限于 tiling 布局的厂商私有语义，不作支持）。OpenGL 渲染器同样走 dma_buf 导入，但部分 Mesa 驱动对单平面 tiling 组合的导入支持面有限——不支持时自动回落 CPU 上传，画面始终正确。导出前统一执行 `vaSyncSurface` 栅栏，确保外部消费读到完整帧。
>
> **Android 上的硬件解码与零拷贝：** MediaCodec 后端经 Surface/AHardwareBuffer 输出（含 c2 硬件解码器优先策略），解码内容经 GLES/EGL 桥接为 AHB，由 Skia GPU 渲染器同设备直接采样上屏——真机验证通过。跨厂商设备保留 ByteBuffer CPU 路径作为回落。音频经 OpenSL ES / AAudio 输出（已实现）。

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
- **处理模式**：`Mode = ProcessingMode.Fastest` 会关闭音视频同步与实时节流，用于批处理 / 离线场景（转码、ML 推理）；`RealTime` 为正常播放的默认模式。

## 使用注意事项

- **异步 / 同步分界。** 含 I/O 的操作暴露异步签名（`OpenAsync`、`StopAsync`、`SeekAsync`）并接受 `CancellationToken`。纯内存态切换（`PlayAsync`、`PauseAsync`）是快速的同步 await，不接收令牌。优先使用 `await` 而非阻塞调用。
- **帧借用。** 在 `VideoFrameAvailable` / `AudioDataAvailable` 回调中你只能*读取*所给帧，并须同步拷贝所需数据；回调返回后切勿 `Dispose` 或持有该引用。
- **AOT 发布。** 由于本库 `IsAotCompatible`，宿主应用可发布为 NativeAOT。原生解码器 / 渲染器库（如 FFmpeg / LibVLC）须随发布产物一同部署。
- **日志。** LingFan.Media 仅依赖 `Microsoft.Extensions.Logging.Abstractions`；具体 `ILoggerFactory` 由宿主应用提供。

## 许可证

基于 **Apache License, Version 2.0** 授权——见 [LICENSE](LICENSE)。第三方 LGPL 组件（FFmpeg、LibVLC）的合规说明见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。

## 编解码与专利声明

- **本库是什么。** 灵泛媒体自有代码仅由四部分构成：函数绑定（P/Invoke 声明）、管线编排、帧调度/零拷贝互操作，以及容器（如 MP4）结构解析——后者只读取封装结构并把压缩数据 packet 原样转交解码器。本库**不包含、不实现、不提供**任何编解码算法（无熵编码、变换、运动补偿、参考帧重建）。全部压缩/解压运算由**不属于本项目**的执行体完成：操作系统内置组件（Media Foundation、MediaCodec、AVFoundation）、GPU 驱动，或你自行部署的第三方共享库（FFmpeg、libvlc）。
- **我们分发什么。** 本仓库与全部 NuGet 包**不含** FFmpeg/LibVLC 或任何第三方编解码源码、静态库与二进制——只有本项目自有 Apache-2.0 程序集与宽松许可证的纯托管依赖。原生共享库由宿主应用部署时自行放置，运行时动态加载、可独立替换。
- **不提供专利授权。** Apache-2.0 许可证仅覆盖本项目自有代码；它与本仓库任何内容均不授予第三方编解码专利（H.264/AVC、H.265/HEVC、AAC 等）的许可——此类专利由各自权利人/专利池（如 Via Licensing Alliance、Access Advance）独立管理。你的产品是否需要此类许可，取决于启用的格式、分发形态、数量与司法辖区；该评估与所需许可的取得是集成方/分发方自身的责任。注意：调用系统组件或 GPU 驱动时，编解码实现由平台/硬件厂商提供（且通常已由其取得许可），并非由你分发。
- **后端可选、可插拔、非核心。** 每个后端均可整体移除而不影响核心契约，且仅调用操作系统、GPU 驱动或第三方库公开文档化的 API——不反向工程、不修改、不合并其内部实现。注册哪些后端、部署哪些原生库由你决定，对应义务亦随之确定。

本声明为工程层面的事实披露，不构成法律意见。[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) 第 9 节提供可逐项核查的构成清单与按分发情形划分的责任归类表。
