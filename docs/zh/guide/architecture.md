---
title: 架构总览
sources: ["src/Infrastructure/LingFan.Media.Core/MediaPlayer/MediaPlayer.cs", "src/Infrastructure/LingFan.Media.Core/Playback/VideoPipeline.cs", "src/Infrastructure/LingFan.Media.Core/Playback/FrameChannel.cs", "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Core/IFrameChannel.cs", "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Renderers/IVideoRendererFactory.cs", "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Platforms/IPlatformServices.cs", "src/Infrastructure/LingFan.Media.Consumers/Sinks/ProcessingFrameSink.cs", "src/Infrastructure/LingFan.Media.Composition/Builder/MediaBuilder.cs"]
symbols: ["IMediaPlayer", "IFrameChannel", "IFrameSink", "IVideoRenderer", "IVideoRendererFactory", "IAudioOutput", "IMediaClock", "IBufferManager", "IMediaSession", "IHeadlessFrameConsumer", "IHeadlessAudioConsumer", "VideoFrame", "AudioFrame", "IGpuPresenter", "IPlatformServices", "MediaBuilder"]
lang: zh
---

# 架构总览

LingFan.Media 是一个分层、契约驱动的系统。契约层是其余各层共同依赖的「法律」；核心编排播放，不感知任何具体后端或 UI；后端、渲染器、呈现器与输出经依赖注入接入。

## 模块图

所有项目名都带 `LingFan.Media.` 前缀；下表使用短名，并对应 `src/` 下的真实目录。

| 领域 | 项目 | 职责 |
|---|---|---|
| Infrastructure | `Abstractions` | 跨层契约：接口、模型、枚举、事件与帧/资源所有权语义。零实现，仅引用 BCL 与 DI/日志抽象。 |
| Infrastructure | `Core` | 播放编排：会话生命周期、时钟、缓冲、帧路由、管线与管线宿主。只引用 `Abstractions`。 |
| Infrastructure | `Playback` | 后端分组与回退：按后端名把解封装器与解码器分组，并按偏好、格式/来源记忆或注册顺序选择。 |
| Infrastructure | `Sources` | 媒体来源：本地文件、包装流与 HTTP(S) 网络流，含范围请求与 SSRF 防护。 |
| Infrastructure | `Formats`、`Formats.MP4` | 容器探测、元数据与解封装基础设施（`Formats`）；纯托管 MP4/MOV 解封装器（`Formats.MP4`）。 |
| Infrastructure | `Video`、`Audio` | 音视频轨道模型、处理链、音效、混音、音量与管线配置。 |
| Infrastructure | `Composition` | 各 `AddXxx()` 扩展共用的流式注册原语：`MediaBuilder`、`MediaOptions`、延迟解析与平台注册钩子。 |
| Infrastructure | `Consumers` | 无头消费：处理帧/音频 Sink，以及无操作渲染器/音频输出注册（`AddHeadlessRenderer()`、`AddSilentAudioOutput()`）。 |
| Infrastructure | `Interop` | 共享原生互操作辅助。`ComVTable` 是 COM 类 Windows 路径与 OpenSL ES 共用的唯一虚表槽位派发实现。 |
| Infrastructure | `Extensions` | DI 组合根：`AddLingFanMedia()`、命名 HTTP 客户端、核心服务注册与管线选项。 |
| Backends | `Backends.FFmpeg`、`Backends.MediaFoundation`、`Backends.VLCNative`、`Backends.MediaCodec`、`Backends.Apple`、`Backends.OpenHarmony` | 共享契约背后的解封装器与音视频/字幕解码器，含各平台的硬件解码路径。 |
| Renderers | `Renderers.Shared`、`Renderers.D3D11`、`Renderers.Vulkan`、`Renderers.OpenGL`、`Renderers.OpenGLES`、`Renderers.Metal` | GPU 视频渲染器：把帧采样或上传到 GPU，持有对应 API 的设备/上下文，绑定渲染目标并呈现或导出 GPU 表面。每次工厂调用都创建新的渲染器实例。 |
| Presenters | `Presenters.Shared`、`Presenters.D3D11`、`Presenters.Vulkan`、`Presenters.OpenGL`、`Presenters.Metal` | 宿主侧 `IGpuPresenter` 实现：把渲染器绑定到宿主提供的原生窗口或图层目标。每个呈现器经 `IVideoRendererFactory.Create()` 创建并拥有自己的渲染器。 |
| Outputs | `Outputs.Shared`、`Outputs.Wasapi`、`Outputs.OpenAL`、`Outputs.Alsa`、`Outputs.OpenSles`、`Outputs.AAudio`、`Outputs.OHAudio`、`Outputs.AppleAudioUnit`、`Outputs.CoreAudio`、`Outputs.AvAudioEngine` | 音频输出工厂与设备引擎：PCM 提交、缓冲、设备位置与音量。`AppleAudioUnit` 是 `CoreAudio` 与 `AvAudioEngine` 共用的底层引擎；`Alsa` 是快速失败桩。各平台支持的音频后端见[平台支持](/zh/guide/platforms)。 |
| GPUShare | `GPUShare.D3D11`、`GPUShare.Vulkan`、`GPUShare.EGL`、`GPUShare.Android`、`GPUShare.Apple` | 底层 GPU 互操作原语：共享设备/上下文句柄、GPU 帧资源、表面导出/导入、格式转换与设备选择。不依赖渲染器或管线。 |
| Apple | `Apple.Shared` | Apple 共享原生原语：CoreFoundation/CoreMedia/CoreVideo/AVFoundation/VideoToolbox/AudioToolbox 绑定、Objective-C 运行时辅助与安全句柄，供 Apple 后端、`GPUShare.Apple`、Metal 渲染器与 Apple 音频输出使用。 |
| Platforms | `Platforms`、`Platforms.Windows`、`Platforms.Linux`、`Platforms.MacOS`、`Platforms.IOS`、`Platforms.Android`、`Platforms.OpenHarmony` | 运行时 OS 探测（`PlatformDetector`，含 OpenHarmony 探测）、按操作系统拆分的 `IPlatformServices` 实现及平台原生互操作辅助。`IPlatformServices` 的能力属性描述已接入的后端与互操作路径，不表示某个会话实际启用。 |

## 依赖方向

依赖单向指向契约：

```mermaid
flowchart TD
    Ext["Extensions"] --> Core
    Ext --> Playback
    Ext --> Sources
    Ext --> Formats
    Ext --> Video
    Ext --> Audio
    Ext --> Composition
    Core --> Abs["Abstractions"]
    Playback --> Abs
    Sources --> Abs
    Formats --> Abs
    Video --> Abs
    Audio --> Abs
    Consumers --> Abs
    Consumers --> Composition
    Composition --> Abs
    Backends --> Abs
    Backends --> Composition
    Backends --> GPUShare
    Backends --> Native["Apple.Shared / Interop / Platforms"]
    Renderers --> Abs
    Renderers --> Composition
    Renderers --> GPUShare
    Renderers --> Native
    Presenters --> Abs
    Presenters --> Composition
    Presenters --> Renderers
    Outputs --> Abs
    Outputs --> Composition
    Outputs --> OutputSupport["Outputs.Shared / AppleAudioUnit / Interop"]
    GPUShare --> Abs
    GPUShare --> Native
    Platforms --> Abs
```

- `Abstractions` 只引用 BCL、`Microsoft.Extensions.DependencyInjection.Abstractions` 与 `Microsoft.Extensions.Logging.Abstractions`。
- `Core`、`Playback`、`Sources`、`Formats`、`Video`、`Audio` 与 `Composition` 引用 `Abstractions`；`Consumers` 与 `Formats.MP4` 还引用 `Composition`。它们都不引用具体后端、渲染器、输出或 UI 框架。
- `Extensions` 是组合根：引用 `Core`、`Playback`、`Sources`、`Formats`、`Video`、`Audio`、`Composition` 与 `Abstractions`。具体后端、渲染器与输出由各自的 `AddXxx()` 扩展接入。
- `Interop` 与 `Apple.Shared` 是不引用其它工程的本地原生支持库。`GPUShare.*` 引用 `Abstractions`，并按需引用原生支持工程（`Interop`、`Apple.Shared` 或 `GPUShare.Android`），不引用后端、渲染器或管线。
- 后端引用 `Abstractions`、`Composition` 及其所需的 GPU/原生支持（`GPUShare.*`、`Apple.Shared`、`Interop`、用于 OpenHarmony 探测的 `Platforms`），不引用渲染器、呈现器或 UI 框架。
- 渲染器引用 `Abstractions`、`Composition`、`Renderers.Shared` 及 GPU/原生支持，不引用后端、呈现器或 UI 框架。
- 呈现器引用 `Abstractions`、`Composition`、`Presenters.Shared` 与对应的渲染器包；句柄解析与窗口所有权属于宿主。
- 音频输出包引用 `Abstractions`、`Composition` 及其所需的共享支持（`Outputs.Shared`、`AppleAudioUnit`、`Interop`）；`Alsa` 桩只引用 `Abstractions` 与 `Composition`。Apple 音频包不引用 Apple 后端。
- 按操作系统拆分的平台包只引用 `Abstractions`（Linux 另引用 DI 抽象以提供 `AddVaApi()`）；`Platforms` 探测包不引用其它工程。平台服务不引用后端或渲染器；其能力属性报告的是这些层已实现的路径。
- UI 宿主集成（Avalonia、AwAUI、MAUI）位于独立的 [LingFan.Media.UI](https://github.com/MoFeng-02/LingFan.Media.UI) 仓库；依赖方向是 UI 依赖这些包，绝不反向。
- 被两个以上层引用的类型住在 `Abstractions`；仅单模块使用的类型留在该模块内。

## 帧路由

视频帧经唯一通道流动。无头消费者与 UI 消费者之间不存在第二条分歧投递路径。

```mermaid
flowchart LR
    VP["VideoPipeline"] --> Sink["videoFrameSink 回调"]
    Sink --> CH["FrameChannel.Emit"]
    CH --> S1["IFrameSink 订阅者"]
    CH --> S2["IFrameSink 订阅者"]
    CH --> EV["VideoFrameAvailable 事件外观"]
```

- `IFrameChannel` 是端口：`Subscribe(IFrameSink)`、`Unsubscribe(IFrameSink)`、`Emit(VideoFrame)`。`IFrameSink.OnFrame(VideoFrame)` 收到的是**只读借用**——sink 不得释放该帧，也不得在调用返回后持有引用（多播订阅下这样做会导致释放后使用）。
- CPU 借用帧的资源实现只读接口 `ISoftwareFrameResource`，每个订阅者持有独立的像素副本，回调结束后由通道释放；订阅者无法改写源帧或其他订阅者的副本。GPU 借用帧仍是只读零拷贝视图。CPU 多播的额外复制与内存占用应纳入高吞吐场景预算。
- 公共的 `IMediaPlayer.VideoFrameAvailable` 事件是该通道之上的 `Action<VideoFrame>` 适配器。高级消费者（录制、缩略图、推理）可直接实现 `IFrameSink` 并订阅。
- 无头消费者辅助类（`ProcessingFrameSink`、`ProcessingAudioSink`）实现 `IHeadlessFrameConsumer` / `IHeadlessAudioConsumer` 并接入播放器；UI 宿主订阅同一通道，把帧交给呈现器，再由呈现器交给自己的渲染器。
- 消费者需要跨回调保留帧时，通过显式 `TryCopy`（或共享资源的 `TryClone`）取得独立持有的新帧；只读 `ISoftwareFrameResource` 借用资源不支持 `TryClone`，须用 `TryCopy`；管线负责释放借出的原帧。

## 统一端口（及一处有意的非对称）

- **视频**经 `IFrameChannel` / `IFrameSink` 路由，任意数量的消费者可观察同一批解码帧。
- **音频**直接提交到 `IAudioOutput.Submit`，绕过视频同步器。这一非对称是有意的：音频是计时主时钟，按自身时钟推送到设备，而视频相对该时钟节流。

## 无头优先

每一帧上屏画面都来自无头消费者所用的同一条帧通道。UI 宿主驱动绑定到原生窗口或图层目标（HWND、CAMetalLayer、窗口表面）的 `IGpuPresenter`；呈现器经 `IVideoRendererFactory.Create()` 取得自己的渲染器，将其绑定到该目标，并对通道中的帧调用 `IVideoRenderer.Present`。核心绝不自行创建原生窗口——渲染总是合成进宿主表面，因此 UI 控件可自由覆盖视频。没有宿主时，消费者直接订阅通道，或使用 `Consumers` 提供的无操作注册。

## 会话隔离与 DI 生命周期

- 系统级工厂（流工厂、解码/渲染/输出工厂、编解码注册表）是**单例**，在组合根注册一次。
- 每个 `IMediaPlayer` 拥有独立**会话**（`IMediaSession`）：自己的 `IMediaClock`、`IBufferManager`、队列、管线与渲染器实例。会话对象在 `OpenAsync` 内创建，而非构造函数中，因此播放器可廉价构造、稍后打开。
- `IVideoRendererFactory.Create()` 每次调用返回**新的渲染器实例**。工厂可以持有共享的 GPU 设备/上下文（D3D11、Vulkan、Metal、OpenGL），但每个渲染器拥有自己的交换链、渲染目标绑定与会话状态；D3D11 与 Vulkan 同样遵循每次创建新实例的契约。
- 播放器在会话装配时创建并拥有自己的渲染器；释放会话时对其 Detach 并 Dispose。每个 UI 呈现器也调用 `Create()` 并拥有自己的渲染器，在释放时 Detach 并 Dispose。
- 因此，每个播放会话拥有独立的时钟、缓冲、管线与渲染器实例。GPU 设备/上下文可在工厂层共享，但渲染目标、交换链与会话状态不跨播放器共享。
