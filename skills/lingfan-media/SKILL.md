---
name: lingfan-media
description: 正确接入和使用 LingFan.Media .NET 10 媒体库，面向外部应用开发者与 AI。用于安装 NuGet 包、注册服务、创建播放器、处理文件/网络/流媒体源、消费解码帧、选择解码后端/渲染器/音频输出，以及排查常见接入错误。
license: Apache-2.0。FFmpeg 和 LibVLC 仅通过动态链接使用；完整条款见仓库中的 THIRD_PARTY_NOTICES.md。
compatibility: 适用于面向 .NET 10 的应用。使用 FFmpeg、LibVLC、Linux VAAPI 等后端时，相应原生库必须随应用部署。
metadata:
  audience: external-consumers
  language: csharp
---

# LingFan.Media

用本 Skill 生成或审查使用 LingFan.Media 的应用代码。它面向库的**外部使用方**，不是核心库维护者的第二套规则。

## 它是什么

LingFan.Media 是一个 .NET 10 的模块化、依赖注入驱动的媒体基础设施。它把媒体源解码后的帧，经同一条帧通道送到渲染或处理代码。

```text
video   IMediaSource -> IMediaDemuxer -> IVideoDecoder -> IFrameChannel -> IVideoRenderer / IFrameSink
audio   IMediaSource -> IMediaDemuxer -> IAudioDecoder -> IAudioOutput
```

不要把它当成传统播放器框架。合成、特效、转码、再封装、编码、播放列表和 UI 控件都是下游职责。

## 工作流程

1. 先读 [references/integration-checklist.md](references/integration-checklist.md)，确认 .NET 版本。库当前面向 .NET 10。
2. 只安装应用需要的包。基础组合是 `LingFan.Media.Extensions`、至少一个解码后端、以及 `LingFan.Media.Sources`。无头帧消费加 `LingFan.Media.Consumers`；平台上屏则加匹配的渲染器和音频输出包。
3. 通过 `services.AddLingFanMedia()` 注册，再链式调用选定的 `AddXxx()`。
4. 每个独立会话用 `IMediaPlayerFactory.Create()` 新建播放器。
5. 打开一个 `IMediaSource`，再调用 `PlayAsync()`。播放器用 `await using` 管理。
6. 无头处理时，在订阅 `VideoFrameAvailable` 或 `AudioDataAvailable` 前，注册 `AddHeadlessRenderer()` 和 `AddSilentAudioOutput()`。
7. 按平台选包和扩展方法时，读 [references/package-selection.md](references/package-selection.md)。
8. 决定帧所有权和生命周期时，读 [references/frame-consumption.md](references/frame-consumption.md)。
9. 生成代码从 [examples/headless-file-analysis.cs](examples/headless-file-analysis.cs) 或 [examples/backend-fallback.cs](examples/backend-fallback.cs) 起步。
10. 交付生成代码前，按 [references/integration-checklist.md](references/integration-checklist.md) 逐项检查。

## 硬契约

- **帧是借来的。** `VideoFrameAvailable` 和 `AudioDataAvailable` 传入的 `VideoFrame` / `AudioFrame` 只读，且只在回调内有效。不得释放它、保留它，或在回调返回后访问它。
- **跨回调持有必须走显式 API。** 在回调内用 `TryClone` 取得共享引用，或用 `TryCopy` 取得独立副本；产出的帧按其契约释放。两者都可能返回 false，此时同步拷贝需要的数据到调用方自有内存。
- **无头帧消费必须注册无头渲染器。** 没有 UI 但要收帧时，注册 `AddHeadlessRenderer()`。不要注册 D3D11 这类平台 GPU 渲染器后干等 `VideoFrameAvailable`。
- **会话互相隔离。** 每次 `Create()` 都返回新播放器。不要在播放器之间共享时钟、缓冲或管线。
- **优先 `await player.DisposeAsync()`。** `StopAsync()` 只发出停止信号，不等待管线线程；同步 `Dispose()` 只是兜底。
- **守住异步边界。** `OpenAsync`、`SeekAsync` 要 await。不得用 `.Wait()`、`.Result`、`GetAwaiter().GetResult()` 阻塞。`PlayAsync`、`PauseAsync`、`StopAsync` 虽返回 `Task`，本质是内存态操作。
- **不伪造异步。** 不要用 `Task.Run` 掩盖卡顿、跳帧或启动阻塞。先查队列语义、时钟、线程亲和、解码器契约和真实 I/O。
- **输出组件与平台匹配。** D3D11/WASAPI、Vulkan 或 OpenGL/OpenAL、Metal/CoreAudio、移动端输出不可互换。
- **平台限定 API 要有平台目标。** `AddMediaFoundation()` 仅限 Windows；示例或应用使用它时，目标框架应为 `net10.0-windows`，并保留平台兼容性分析。
- **原生库随应用部署。** 使用相应后端时，FFmpeg（`avcodec`、`avformat`、`avutil`、`swscale`）、LibVLC（`libvlc`、`libvlccore`）和 Linux VAAPI 组件是运行时依赖。
- **尊重网络源防护。** `NetworkMediaSource` 默认拒绝非 HTTP(S) 协议、私有/回环/链路本地/保留地址，定位依赖 Range 支持。对不可信输入不得绕过这些检查。

## 权威资料与冲突处理

本 Skill 未覆盖的内容，以仓库为准：

- 快速开始：`docs/guide/getting-started.md` 与 `docs/zh/guide/getting-started.md`
- 平台矩阵：`docs/guide/platforms.md` 与 `docs/zh/guide/platforms.md`
- 后端行为：`docs/guide/backends.md` 与 `docs/zh/guide/backends.md`
- 媒体源：`docs/guide/media-sources.md` 与 `docs/zh/guide/media-sources.md`
- 异步纪律：`docs/guide/async-sync.md` 与 `docs/zh/guide/async-sync.md`
- 生成的 API 参考：`docs/api/` 与 `docs/zh/api/`
- UI 宿主：独立的 LingFan.Media.UI 仓库

若平台状态、包名或 API 签名与本 Skill 冲突，以当前仓库及其生成的 API 参考为准，并明确指出冲突，不要猜测。
