---
title: "IMediaPlayer"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Player/IMediaPlayer.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IMediaPlayer", "OpenAsync", "PlayAsync", "PauseAsync", "StopAsync", "SeekAsync", "State", "Position", "Duration", "Volume", "IsMuted", "PlaybackRate", "Mode", "Session", "StateChanged", "ErrorOccurred", "PositionChanged", "SubtitleReceived", "AudioDataAvailable", "VideoFrameAvailable", "VideoDroppedFrames"]
lang: "en-US"
---
# IMediaPlayer

Source: [`IMediaPlayer.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Player/IMediaPlayer.cs)

Top-level media player interface.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public interface IMediaPlayer : IDisposable, IAsyncDisposable
```

## Remarks

线程安全：公共方法线程安全，可在任意线程调用。

**CancellationToken 传播策略**：OpenAsync / StopAsync / SeekAsync 接受 CT；PlayAsync / PauseAsync 有意不接——这两个方法签名上不提供取消，实现内部可能仍含等待（seek 复位、管线启停），失败经 `ErrorOccurred` 上报而非靠取消令牌。

## Members

### OpenAsync

```csharp
Task OpenAsync(IMediaSource source, CancellationToken ct = default);
```

Open the media source. Support cancellation.

**Parameters**

- `source`: Media source.
- `ct`: Cancel token.

**Returns**: Represents the task that opens the operation; Throws exceptions on failure (fatal error channel, see `ErrorOccurred` remarks).

### PlayAsync

```csharp
Task PlayAsync();
```

Start playback (pure memory state transition, no CT).

**前置条件**：媒体源须已成功打开，且状态处于就绪（Idle）/Paused/Stopped/Ended；未打开、Opening/Buffering/Error 态调用抛 `InvalidOperationException`（不启动管线、不改状态）。

**幂等**：Playing 态重复调用直接返回，不重启管线。

**失败语义**：守卫拒绝抛异常（不发错误事件）；启动过程中的失败经 `ErrorOccurred` 上报、不抛出。

**Returns**: Represents the task that plays the start operation; Failures during startup are reported by `ErrorOccurred`.

### PauseAsync

```csharp
Task PauseAsync();
```

Pause playback (pure memory state transition, no CT).

**Returns**: Represents a task that pauses state transitions.

### StopAsync

```csharp
Task StopAsync(CancellationToken ct = default);
```

Stop playing. No blocking, no waiting for pipeline threads to exit; `ct` Currently not accepted (reserved bit).

**停止语义**：只下发停止请求并返回已完成的 Task，**忽略 `ct`**，也不等待解码/渲染线程真正退出——停止是异步完成的。保留该参数，使「等待式停止」落地时不破坏签名。

因此调用方不得把本方法返回视为「管线线程已停」的凭据；需要该保证时应自行等待或重新 `OpenAsync`。

**Parameters**

- `ct`: Cancel tokens (reserved bits, currently implemented not accepted, see remarks).

**Returns**: Tasks completed immediately after issuing a stop request; **No** means the pipeline thread has exited.

### SeekAsync

```csharp
Task SeekAsync(TimeSpan position, CancellationToken ct = default);
```

Locate to the specified location. Support cancellation.

**失败语义**：定位失败必须**抛异常**而不是静默返回——实现先触发 `ErrorOccurred`（`SeekFailed`）再抛出原异常，调用方可只处理异常，也可只订阅事件。

**前置条件**：媒体源须已成功打开且状态非 Opening/Error——此时没有可定位的解封装器，定位无从执行。违反前置条件抛 `InvalidOperationException`（守卫拒绝，不发错误事件、不动时钟与缓冲）。

**精度**：上层只承诺「已下发定位请求」，落点精度由解封装器决定（见 `IMediaDemuxer.SeekAsync` 的返回值语义）。

**Parameters**

- `position`: Target location.
- `ct`: Cancel token.

**Returns**: Tasks representing positioning operations; Location failed to throw an exception (see remarks).

### State

```csharp
MediaState State { get; }
```

Current playback status.

### Position

```csharp
TimeSpan Position { get; }
```

Current playback position (read from Clock).

### Duration

```csharp
TimeSpan Duration { get; }
```

Total media time.

### Volume

```csharp
float Volume { get; set; }
```

Volume (0.0~1.0).

### IsMuted

```csharp
bool IsMuted { get; set; }
```

Whether to mute.

### PlaybackRate

```csharp
float PlaybackRate { get; set; }
```

Playback rate (1.0 = normal).

音频域经保音调时间拉伸支持倍速，视频域按缩放后的主时钟呈现，两域独立生效。含音频轨的会话由音频提交进度锚定主时钟，拉伸使提交节奏随倍速缩放。

**能力回退**：时间拉伸引擎不可用（如未注册提供拉伸的后端）时，含音频轨的会话倍速暂不生效，实现记录告警披露；纯视频会话不受影响。

### Mode

```csharp
ProcessingMode Mode { get; set; }
```

Headless / server-side processing mode (default `RealTime`, switchable `Fastest`).
When setting `Fastest`, audio-video synchronization is disabled, and headless audio output is not throttled in real time,
All video frames are released directly, suitable for batch processing scenarios where transcoding or offline ML are faster and better.
Can be set before or after `OpenAsync`; Set to take effect immediately after opening (synchronized memory operation, no I/O).

### Session

```csharp
IMediaSession? Session { get; }
```

Current playback session (null when not open).

### StateChanged

```csharp
event EventHandler<MediaStateChangedEventArgs> StateChanged;
```

State change event.

Only state migration is notified, without carrying error details; Illegal/ignored migrations will not trigger this event.

### ErrorOccurred

```csharp
event EventHandler<MediaErrorEventArgs> ErrorOccurred;
```

Error event.

只通报错误，**不隐式改变状态**：订阅方收到后不得假定 `State` 已变为 `Error`。

致命错误另有通道——`OpenAsync` 会抛出异常并由实现把状态置为 `Error`，此时本事件与 `StateChanged` 都会出现，但**两者先后顺序不作保证**，订阅方须各自幂等处理，不得依赖次序推断因果。

### PositionChanged

```csharp
event EventHandler<TimeSpan> PositionChanged;
```

Location change event.

### SubtitleReceived

```csharp
event EventHandler<SubtitleFrame?> SubtitleReceived;
```

Subtitle frame arrival event (null = no active subtitles, UI clears display).

### AudioDataAvailable

```csharp
event Action<AudioFrame>? AudioDataAvailable;
```

音频采样数据到达事件（供 AudioVisualizer 等可视化器消费）。
由音频管线在每帧提交给输出前**同步触发**（音频管线线程），
订阅方**仅可只读借用**传入的 `AudioFrame`：须在回调内同步拷贝所需数据
（PCM 字节 / 采样格式 / 采样率 / 声道数），**不得 Dispose、不得跨线程持有该帧引用**。
未订阅时不触发（零额外开销）。

The event parameter is contract layer type `AudioFrame`, compliant with zero external references.

### VideoFrameAvailable

```csharp
event Action<VideoFrame>? VideoFrameAvailable;
```

视频帧到达事件（供 Skia 软渲染 Presenter 等消费）。
由视频管线在 `SyncAction.Present` 分支、且 UI 已订阅（Skia 模式）时**同步触发**
（视频管线线程），订阅方**仅可只读借用**传入的 `VideoFrame`：须在回调内同步拷贝所需数据
（像素缓冲 / 宽高 / 像素格式），**不得 Dispose、不得跨线程持有该帧引用**。
未订阅（D3D11 原生 GPU 模式）时管线直接 Present 到已 Attach 的共享 SwapChain，不触发此事件，保持零额外开销。

The event parameter is contract layer type `VideoFrame`, compliant with zero external references.

### VideoDroppedFrames

```csharp
long VideoDroppedFrames { get; }
```

Cumulative video frame loss (diagnostic/observable, read-only). Including the final frame of playback that was judged as Drop by the synchronizer rather than rendered.
