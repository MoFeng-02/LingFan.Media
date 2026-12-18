# OpenHarmony 后端（LingFan.Media.Backends.OpenHarmony）

基于 OpenHarmony NDK 媒体 API 的解码后端：AVSource/AVDemuxer 解封装 + AVCodec（Buffer 模式）音视频解码。

## 定位

- 平台：OpenHarmony / HarmonyOS NEXT（API 20+，同步查询接口要求）。
- 输出：CPU 软件帧（YUV）。GPU 零拷贝出帧不由本后端提供。
- 注册：`services.AddLingFanMedia().AddOpenHarmony()`。OHOS 必须显式注册——NativeAOT 产物 RID 是 linux-musl-*，OS 自动探测无法识别 OHOS。

## 用法

```csharp
services.AddLingFanMedia()
    .AddOpenHarmony(o => o.PreferHardwareDecoder = true)
    .AddHeadlessRenderer()   // 或平台渲染器
    .AddSilentAudioOutput(); // 或平台音频输出
```

## 结构

- `Interop/`：按 NDK 头文件手写的 `[LibraryImport]` 声明（每库一文件）与键名符号读取。
- `Demuxer/`：AVSource/AVDemuxer 解封装；受管数据源桥统一走 `IMediaStream`（网络源复用 Sources 的 SSRF 策略）；多轨按 PTS 交错。
- `Decoders/`：AVCodec Buffer 模式视频/音频解码（同步查询）；硬解组件优先、软件回落；呈现序重排；EOS 两阶段排空。

## 注意事项

- 平台门控在 `OpenAsync` / `Initialize` 内执行（`OpenHarmonyRuntime`，libc 符号探测）；注册不触原生库。
- 时间戳统一微秒（OHOS 契约），流时间基 1/1000000。
- 真机应用沙箱会以 SIGSYS 拒绝白名单外的系统调用探测，运行时需在最终共享库内链入 `syscall()` 拦截对象。
