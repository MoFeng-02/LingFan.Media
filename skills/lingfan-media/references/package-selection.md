# 包选择

为 LingFan.Media 应用选择包和注册方法时读这份参考。

## 基础组合

每个应用都需要：

- `LingFan.Media.Extensions`，提供 `AddLingFanMedia()`
- 至少一个解码后端包
- 使用 `FileMediaSource`、`NetworkMediaSource`、`StreamMediaSource` 时需要 `LingFan.Media.Sources`

`AddLingFanMedia()` 注册共享基础设施和后端回退播放器工厂，但**不注册**具体的解封装器或解码器；那由各后端的 `AddXxx()` 完成。没有后端能打开某源时，打开媒体会抛 `MediaBackendUnsupportedException`。

## 先选消费形态

| 目标 | 包 | 注册方式 |
| --- | --- | --- |
| 无头文件处理、推理、缩略图、离线分析 | `LingFan.Media.Extensions`、`LingFan.Media.Backends.FFmpeg`、`LingFan.Media.Sources`、`LingFan.Media.Consumers` | `.AddLingFanMedia().AddFFmpeg().AddHeadlessRenderer().AddSilentAudioOutput()` |
| Windows 可见播放 | `LingFan.Media.Extensions`、`LingFan.Media.Backends.FFmpeg` 和/或 `LingFan.Media.Backends.MediaFoundation`、`LingFan.Media.Renderers.D3D11`、`LingFan.Media.Outputs.Wasapi`、`LingFan.Media.Sources` | `.AddLingFanMedia().AddFFmpeg().AddD3D11Renderer().AddWasapiOutput()` |
| Linux 播放 | `LingFan.Media.Extensions`、`LingFan.Media.Backends.FFmpeg`、Vulkan 或 OpenGL 渲染器包、`LingFan.Media.Outputs.OpenAL`、`LingFan.Media.Sources` | `.AddLingFanMedia().AddFFmpeg().AddVulkanRenderer().AddOpenALOutput()` |
| 后端回退 | 核心包加两个或更多后端包 | 首选后端先注册；回退顺序跟注册顺序一致 |

权威包地图在仓库 README；权威平台矩阵在 `docs/guide/platforms.md` 及其中文版。

## 无头不是可省细节

应用没有宿主 UI 但要消费帧时，用 `LingFan.Media.Consumers`。

- `AddHeadlessRenderer()` 注册 NoOp 视频渲染器，让播放器在没有窗口或 GPU 设备时运行。
- `AddSilentAudioOutput()` 丢弃音频采样。媒体有音轨但应用不需要发声时使用。
- 这两个注册配合 `player.VideoFrameAvailable`、`player.AudioDataAvailable` 或处理 sink 使用。

不要在无头消费者里注册 `AddD3D11Renderer()` 然后等 `VideoFrameAvailable`。D3D11 路径可经原生 GPU 渲染器直接呈现，不触发该事件。

## 后端选择

注册多个后端即启用回退。默认工厂按注册顺序尝试，并记住某个容器与编码组合上次成功的后端。

```csharp
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddMediaFoundation();
```

只有应用必须强制指定后端时，才用接受显式后端组的 `IMediaPlayerFactory.Create(...)` 重载。

## 平台注意

- Windows：D3D11、Vulkan 或 OpenGL 渲染，WASAPI 输出。Media Foundation、FFmpeg、LibVLC 都是可选后端。`AddMediaFoundation()` 是 Windows 限定 API，调用工程应使用 `net10.0-windows` 目标并保留平台兼容性分析。
- Linux：硬解用 FFmpeg 配 VAAPI，渲染用 Vulkan 或 OpenGL，输出用 OpenAL。使用 VAAPI 时随应用部署 `libva`、`libdrm`。
- Android：MediaCodec 后端，配平台支持的呈现桥接，输出用 AAudio 或 OpenSL ES。
- Apple：Apple 后端、Metal 渲染，输出按文档选 CoreAudio、AVAudioEngine 或 AudioUnit。
- OpenHarmony / HarmonyOS NEXT：显式注册 `AddOpenHarmony()`，输出用 `AddOHAudioOutput()`。不要依赖自动 Linux 平台探测。

## 不要做的事

- 不要默认装全家桶。LingFan.Media 没有必须装齐的包集合。
- 不要假设有 WebRTC 或 GStreamer；它们在范围外。
- 不要为处理后的帧另开第二条投递路径。无头消费者和渲染器共享同一条帧通道。
- 不要为填齐另一路而虚构空渲染器或空音频输出。纯音频和纯视频装配都是合法的。
