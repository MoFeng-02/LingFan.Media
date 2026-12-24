# 接入检查清单

交付使用 LingFan.Media 的应用代码前，逐项检查。

## 工程与包

- [ ] 应用目标框架与库版本要求同代。当前库面向 .NET 10。
- [ ] 引用了 `LingFan.Media.Extensions`。
- [ ] 至少引用并注册一个解码后端。
- [ ] 使用 `FileMediaSource`、`NetworkMediaSource`、`StreamMediaSource` 时引用了 `LingFan.Media.Sources`。
- [ ] 无头帧消费引用了 `LingFan.Media.Consumers`。
- [ ] 渲染器和音频输出包与目标平台匹配。
- [ ] 使用 `AddMediaFoundation()` 等 Windows 限定 API 时，工程目标为 `net10.0-windows` 且未关闭平台兼容性分析。
- [ ] 必需原生库已纳入应用部署计划。

## 注册

- [ ] 注册以 `services.AddLingFanMedia()` 开始。
- [ ] 后端注册跟在核心调用后，例如 `.AddFFmpeg()`。
- [ ] 无头处理注册了 `.AddHeadlessRenderer()` 和 `.AddSilentAudioOutput()`。
- [ ] 多个后端按预期回退顺序注册。
- [ ] 代码解析 `IMediaPlayerFactory`，而不是具体播放器实现。
- [ ] 每个独立播放或处理会话新建一个播放器。

## 播放与生命周期

- [ ] 播放器用 `await using` 持有，或显式 `await DisposeAsync()`。
- [ ] `OpenAsync`、`SeekAsync` 被 await，并在合适处传入取消令牌。
- [ ] 代码没有对播放器操作调 `.Wait()`、`.Result`、`GetAwaiter().GetResult()`。
- [ ] 代码没有假设 `StopAsync()` 意味着管线线程已退出。
- [ ] 非法状态调用没有被宽泛吞异常掩盖。

## 帧

- [ ] `VideoFrameAvailable`、`AudioDataAvailable` 把回调帧当只读借用值。
- [ ] 消费方代码没有释放回调帧。
- [ ] 没有回调帧引用逃出回调。
- [ ] 回调后使用走 `TryClone`、`TryCopy`，或同步拷进调用方自有内存。
- [ ] 拷贝 CPU 像素数据时尊重 `SoftwareFrameResource.Stride`。
- [ ] `ColorInfo` 存在时传给色彩转换代码。
- [ ] `RotationDegrees` 由呈现端应用，不假设已烘进像素。

## 源与网络

- [ ] 本地文件用 `FileMediaSource`。
- [ ] HTTP/HTTPS 源用 `NetworkMediaSource`，对不可信输入保留默认防护。
- [ ] 调用方自有流用 `StreamMediaSource`，调用方负责流寿命与线程安全。
- [ ] 服务器不支持 HTTP Range 时，不承诺网络定位。

## 输出复查

- [ ] 生成代码没有在本库里虚构 UI 控件、编码器、转码、再封装、播放列表或特效 API。
- [ ] 平台支持结论链接到平台矩阵，不复制会过期的状态。
- [ ] 包名与 API 名称已对当前仓库或生成的 API 参考核对。
- [ ] 本 Skill 与仓库的任何冲突都明确指出。
