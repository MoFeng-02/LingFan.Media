---
title: 平台支持
sources: ["README.zh.md", "src/Backends/LingFan.Media.Backends.FFmpeg/LingFan.Media.Backends.FFmpeg.csproj", "src/Backends/LingFan.Media.Backends.MediaCodec/LingFan.Media.Backends.MediaCodec.csproj", "src/Backends/LingFan.Media.Backends.MediaFoundation/LingFan.Media.Backends.MediaFoundation.csproj", "src/Backends/LingFan.Media.Backends.Apple/LingFan.Media.Backends.Apple.csproj", "src/Renderers/LingFan.Media.Renderers.Vulkan/LingFan.Media.Renderers.Vulkan.csproj", "src/Renderers/LingFan.Media.Renderers.Metal/LingFan.Media.Renderers.Metal.csproj", "src/Outputs/LingFan.Media.Outputs.Wasapi/LingFan.Media.Outputs.Wasapi.csproj", "src/Outputs/LingFan.Media.Outputs.OpenAL/LingFan.Media.Outputs.OpenAL.csproj", "src/Outputs/LingFan.Media.Outputs.AAudio/LingFan.Media.Outputs.AAudio.csproj", "src/GPUShare/LingFan.Media.GPUShare.Android/LingFan.Media.GPUShare.Android.csproj", "src/Backends/LingFan.Media.Backends.OpenHarmony/LingFan.Media.Backends.OpenHarmony.csproj", "src/Outputs/LingFan.Media.Outputs.OHAudio/LingFan.Media.Outputs.OHAudio.csproj", "src/Infrastructure/LingFan.Media.Abstractions/Models/Frames/VideoColorInfo.cs"]
symbols: ["IVideoRenderer", "IAudioOutput", "IFrameResource", "VideoFrame", "VideoColorInfo", "ColorStandard", "ColorRange", "ColorTransfer", "GPUApiType"]
lang: zh
---

# 平台支持

本页是各平台支持情况的**单一真源**。其他页面链接到此处而非复制矩阵，因此支持状态只陈述一次、保持一致。

状态图例：**已验证** = 在真实硬件上端到端跑通；**已实现** = 代码完成、验证待排期；**部分** = 部分组件就位、尚未完整；**不可用** = 无实现。

## 支持矩阵

| 平台 | 总体 | 解码后端 | GPU 渲染器 | 音频输出 | GPU 零拷贝 |
|---|---|---|---|---|---|
| Windows | 已验证 | Media Foundation、FFmpeg、LibVLC | D3D11、Vulkan、OpenGL | WASAPI | FFmpeg → D3D11 / Vulkan 已验证；OpenGL 已实现；Media Foundation → DXGI 共享纹理 → D3D11 已验证（软解回落 CPU 帧） |
| Linux | 已验证 | FFmpeg（VAAPI）、LibVLC（已实现） | Vulkan、OpenGL | OpenAL | VAAPI → dma-buf → Vulkan 已验证（Intel iHD）；驱动导入受限时 OpenGL 回落 CPU 上传 |
| Android | 已验证（真机） | MediaCodec（优先硬件 `c2`） | 经 GLES / EGL 桥接的 Skia GPU | OpenSL ES、AAudio | MediaCodec → Surface / AHardwareBuffer → GLES/EGL → 同设备 Skia 采样；保留 ByteBuffer CPU 回落 |
| macOS | 已验证（Mac Catalyst 与原生 macOS，虚拟机） | Apple（VideoToolbox / AudioToolbox）、FFmpeg、LibVLC | Metal（经 Mac Catalyst、AwAUI 与 Avalonia 验证） | CoreAudio（已验证）、AVAudioEngine / AudioUnit | VideoToolbox → IOSurface → Metal 已在 x86_64 虚拟机验证；AwAUI 与 Avalonia 的合成零拷贝路径已验证 |
| iOS | x86_64 模拟器已验证；真机硬解待验证 | Apple（已实现） | Metal（模拟器已验证） | AVAudioEngine / AudioUnit（已实现） | 模拟器上 AwAUI 的 Metal → IOSurface 零拷贝已验证；Avalonia 在缺少 ICompositionGpuInterop 时回退 CPU Skia 呈现 |
| **OpenHarmony / HarmonyOS NEXT** | 已实现（模拟器已验证） | OpenHarmony（AVSource / AVDemuxer + AVCodec，Buffer 模式） | AwAUI 探针（ArkTS XComponent + GLES，CPU 位图） | OHAudio | 未做：CPU 软件帧 |

WebRTC 与 GStreamer 明确不在范围（见[解码后端](/zh/guide/backends)）。

## Windows

参考平台。Media Foundation、FFmpeg 与 LibVLC 都能打开本地与网络源。FFmpeg 硬解（D3D11VA / DXVA2）无 CPU 往返地导入 D3D11 与 Vulkan；混合显卡机器上 Vulkan 物理设备自动对齐 D3D11 默认适配器。Media Foundation 硬解（DXVA）交付 DXGI 共享纹理，由 D3D11 渲染器在解码器自有 D3D11 设备上导入——已验证的零拷贝路径，无 CPU 往返；软解或无 DXGI 输出的格式回落 CPU 帧。

## Linux

FFmpeg 配 VAAPI 硬解经 Vulkan 渲染，具备已验证的零拷贝路径（dma-buf 导入，Intel iHD）。表面导出前发出 `vaSyncSurface` 栅栏，因为解码器不隐式同步硬件表面。OpenGL 走同一 dma-buf 导入路径，但在 Mesa 单平面 tiling 导入支持受限处回落 CPU 上传；画面仍正确。OpenAL 提供音频输出。运行时前置条件与硬解配置见[Linux 部署](/zh/guide/linux)。

## Android

真机上屏链为：

```mermaid
flowchart LR
    MC["MediaCodec（Surface 输出）"] --> BR["GLES / EGL 桥接"]
    BR --> AHB["RGBA AHardwareBuffer"]
    AHB --> SK["Skia GPU 渲染器（同设备采样）"]
    MC -. 回落 .-> BB["ByteBuffer CPU 路径"]
```

- 优先硬件解码器（`c2.*`）；失败时释放编解码器并重建，最终以软解兜底。
- 保留 ByteBuffer CPU 路径，作为硬件输出无法导入设备的跨厂商回落。
- **色彩信息随帧透传。** `VideoFrame.ColorInfo`（含 `ColorStandard`、`ColorRange`、`ColorTransfer` 的 `VideoColorInfo`）由解码器输出格式填充，渲染端据此选择匹配的转换矩阵与 range 偏移，而非硬编码单一矩阵。解码器未报告色彩键时使用有文档记载的默认值。这避免了忽略内容元数据时出现的错误矩阵偏色。

## Apple（macOS / iOS）

在 macOS 上，Apple 后端（AVFoundation 解封装、VideoToolbox 硬解、AudioToolbox 音频解码）、Metal 渲染器与 CoreAudio 输出已在 x86_64 macOS 26.x 虚拟机上经 Mac Catalyst MAUI 探针端到端验证（Xcode 26.6、.NET SDK 10.0.303 及其配套 Apple 工作负载：Apple SDK 26.5.10315、MAUI 10.0.20）。同一虚拟机上也验证了原生 macOS 宿主：AwAUI 走 Metal → BGRA IOSurface 零拷贝上屏，Avalonia 走 Composition + `MTLSharedEvent` 时间线信号量与 `IOSurfaceRef`。

iOS 已在 x86_64 模拟器上跑通同一套 Apple 后端：AwAUI 走 Metal → IOSurface 零拷贝路径；Avalonia 12 在模拟器上不提供 `ICompositionGpuInterop`，回退到 CPU Skia 呈现。模拟器没有可用的 VideoToolbox 硬件解码器，真机硬解仍待验证。Apple Silicon 以及 macOS 上的 FFmpeg / LibVLC 后端也尚未验证。

## OpenHarmony / HarmonyOS NEXT

OpenHarmony 后端（AVSource / AVDemuxer + AVCodec，Buffer 模式）交付 CPU 软件帧。
NativeAOT 产物的 RID 是 `linux-musl-*`，操作系统自动探测认不出鸿蒙，宿主要显式
调用 `AddOpenHarmony()`。音频输出通过 `AddOHAudioOutput()` 使用 OHAudio。

解码与上屏已在 x86_64 API 26 HarmonyOS 模拟器上验证：AwAUI 探针在 ArkTS
`XComponent` + OpenGL ES 表面上承载 `GpuViewport`，经 `AwAuiVideoPresenter`
发布 CPU 位图。模拟器不注册任何硬件编解码组件，因此硬解、GPU 零拷贝与真机行为
（包括沙箱 seccomp 拦截）仍待真机验证。

## 按目标选择组件

注册与平台匹配的渲染器与音频输出：

| 目标 | 渲染器 | 音频输出 |
|---|---|---|
| Windows | `AddD3D11Renderer()`（或 Vulkan / OpenGL） | `AddWasapiOutput()` |
| Linux | `AddVulkanRenderer()` 或 `AddOpenGLRenderer()` | `AddOpenALOutput()` |
| Android | Skia GPU 呈现器（UI 层） | OpenSL ES / AAudio 输出 |
| macOS | Metal 渲染器（MAUI：`AddMauiVideoRenderer()`；AwAUI：`AddMetalRenderer()` + `AddAwAuiVideoRenderer()`；Avalonia：`AddCompositionRenderer()`） | CoreAudio（`AddCoreAudioOutput()`） |
| iOS | Metal 渲染器（MAUI：`AddMauiVideoRenderer()`；AwAUI：`AddMetalRenderer()` + `AddAwAuiVideoRenderer()`） | AVAudioEngine / AudioUnit（`AddAvAudioEngineOutput()`） |
| OpenHarmony / HarmonyOS NEXT | AwAUI 探针（`GpuViewport` + `AwAuiVideoPresenter`，CPU 位图） | OHAudio（`AddOHAudioOutput()`） |

解码后端（`AddFFmpeg()`、`AddMediaFoundation()`、`AddVLCNative()`、MediaCodec）独立于渲染器选择；见[解码后端](/zh/guide/backends)。
