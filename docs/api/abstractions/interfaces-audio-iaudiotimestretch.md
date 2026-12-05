---
title: "IAudioTimeStretch"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Audio/IAudioTimeStretch.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IAudioTimeStretch", "IsAvailable", "Rate", "Configure", "Process", "Flush", "Reset"]
lang: "en-US"
---
# IAudioTimeStretch

Source: [`IAudioTimeStretch.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Audio/IAudioTimeStretch.cs)

Audio Tone Tone Time Stretch Engine (Double Speed Playback). Change the number of samples without changing the pitch.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public interface IAudioTimeStretch : IDisposable
```

## Remarks

**1-&gt;N 语义**：一个输入帧可产出 0..N 个输出帧（内部缓冲）。输出帧的
`Timestamp` / `Duration` 按**原始媒体时间**打标
（Duration = 输出样本数 / 采样率 * Rate），`FrameCount` / `Data`
是拉伸后的实际样本。调用方按输出帧逐帧喂主时钟与输出，即在原始媒体进度上按 Rate 推进。

**所有权**：`Process` 接管并 Dispose 输入帧，返回新帧列表，由调用方归还或释放。

**线程**：仅音频管线线程调用，非线程安全；纯 CPU 同步处理，无 I/O、无 async。

**能力自报**：`IsAvailable` 为 false 时引擎不可用，调用方须回退到已披露的倍速限制，不得假定倍速可用。

## Members

### IsAvailable

```csharp
bool IsAvailable { get; }
```

Whether the engine is available (capability self-reported). Caller rollback limit when unavailable.

### Rate

```csharp
double Rate { get; set; }
```

Target speed (1.0 = pass-through). Synchronized by pipelines each turn from the master clock speed.

### Configure

```csharp
void Configure(int sampleRate, int channels, SampleFormat format);
```

配置输入格式；采样率/声道/采样格式变化时重建内部状态。

### Process

```csharp
IReadOnlyList<AudioFrame> Process(AudioFrame frame);
```

处理一帧：接管并 Dispose 输入帧，返回 0..N 个拉伸帧（按原始媒体时间打标）。
Rate=1.0 时透传，返回单帧且不改变样本。

### Flush

```csharp
IReadOnlyList<AudioFrame> Flush();
```

流末冲刷：输出内部缓冲残留的拉伸尾巴（按原始媒体时间打标）。

### Reset

```csharp
void Reset();
```

重置跨位置内部状态（Seek/Flush 后调用）：回到初始静默态，不重分配缓冲。
