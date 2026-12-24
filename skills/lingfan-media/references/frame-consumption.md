# 帧消费

编写接收解码帧的代码时读这份参考。

## 借用帧规则

`player.VideoFrameAvailable` 和 `player.AudioDataAvailable` 交付的是借用帧。回调必须把它当作短寿命、只读的借用：

- 在回调内读元数据和像素；
- 返回前把应用需要的数据拷走；
- 不得释放回调帧；
- 不得在回调返回后保留引用；
- 不得把借用帧交给另一个线程。

`VideoFrame` 和 `AudioFrame` 都适用。

## 回调之后还要用数据

按需要选成本最低的所有权操作：

| 需要 | API | 结果 |
| --- | --- | --- |
| 同一资源多用一会、独立释放 | `frame.TryClone(out VideoFrame? clone)` | 新帧包装，经保留引用共享资源。用完释放克隆体。 |
| 需要独立副本 | `frame.TryCopy(out VideoFrame? copy)` | 独立拥有的帧。GPU 资源的结果可能变成 CPU 帧，像素格式以产物自报为准。 |
| 只需要一次像素或元数据 | 同步拷进调用方自有内存 | 最简单也最安全。 |

两种操作都可能返回 false。必须处理这条路径；不要假设每种帧资源都可共享或可拷贝。

## 视频帧字段

常用字段：

- `Width`、`Height`、`Format`
- `Timestamp`、`Duration`
- `KeyFrame`
- `ColorInfo`
- `RotationDegrees`
- `Resource`

`Resource` 可能是 CPU 内存（`SoftwareFrameResource`）或 GPU 资源。用模式匹配，不要假设具体资源类型。

对 `SoftwareFrameResource`，读 `Data`、`Format`、`Stride`。`Stride` 为 0 表示紧凑布局，大于紧凑行宽则表示带对齐填充的原生缓冲。按行拷贝时必须尊重 stride。

`RotationDegrees` 是呈现元数据。解码像素本身没有预先旋转；90 或 270 度时在呈现端旋转，并注意显示宽高互换。

`ColorInfo` 存在时应传给色彩转换代码。不要对所有内容硬编码同一个 YUV 矩阵。

## 音频帧字段

常用字段：

- `Data`
- `SampleRate`
- `Channels`
- `SampleFormat`
- `Timestamp`
- `Duration`
- `FrameCount`

按 `SampleFormat` 和 `Channels` 解释 `Data`。回调之后还需要 PCM 字节就拷走。

## 批处理模式

离线分析、转码准备、机器学习输入或其他越快越好的工作，设置：

```csharp
player.Mode = ProcessingMode.Fastest;
```

在 `OpenAsync` 前后设置都可以；打开后设置立即生效。正常播放保持默认 `ProcessingMode.RealTime`。

## 处理循环形态

稳健的无头消费者通常是这样：

1. 用 `IMediaPlayerFactory.Create()` 创建播放器。
2. 速度优先时设 `player.Mode = ProcessingMode.Fastest`。
3. 订阅 `StateChanged`，在 `Ended` 或 `Error` 时完成一个 `TaskCompletionSource`。
4. 订阅帧事件，在回调内拷贝或克隆。
5. `OpenAsync`，读 `Duration` 和 `Session` 元数据，然后 `PlayAsync`。
6. 用有界超时等待完成。
7. 调 `StopAsync`，再用 `await using` 释放。

完整形态见 `examples/headless-file-analysis.cs`。
