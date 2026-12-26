---
title: "IAudioTimeStretch"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Audio/IAudioTimeStretch.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IAudioTimeStretch", "IsAvailable", "Rate", "Configure", "Process", "Flush", "Reset", "Reanchor", "ChangeRate", "tail"]
lang: "zh-CN"
---
# IAudioTimeStretch

源码: [`IAudioTimeStretch.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Audio/IAudioTimeStretch.cs)

音频保音调时间拉伸引擎（倍速播放）。改变样本数量而不改变音调。

## 声明

```csharp
namespace LingFan.Media.Abstractions;

public interface IAudioTimeStretch : IDisposable
```

## 备注

**1-&gt;N 语义**：一个输入帧可产出 0..N 个输出帧（内部缓冲）。输出帧的
`Timestamp` / `Duration` 按**原始媒体时间**打标
（Duration = 输出样本数 / 采样率 * Rate），`FrameCount` / `Data`
是拉伸后的实际样本。调用方按输出帧逐帧喂主时钟与输出，即在原始媒体进度上按 Rate 推进。

**所有权**：`Process` 接管并 Dispose 输入帧，返回新帧列表，由调用方归还或释放。

**线程**：仅音频管线线程调用，非线程安全；纯 CPU 同步处理，无 I/O、无 async。

**能力自报**：`IsAvailable` 为 false 时引擎不可用，调用方须回退到已披露的倍速限制，不得假定倍速可用。

## 成员

### IsAvailable

```csharp
bool IsAvailable { get; }
```

引擎是否可用（能力自报）。不可用时调用方回退限制。

### Rate

```csharp
double Rate { get; set; }
```

目标倍速（1.0 = 透传）。由管线每轮从主时钟 Speed 同步。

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

重置跨位置内部状态（Seek/Flush 后调用）：丢弃内部缓冲并回到初始静默态。

### Reanchor

```csharp
void Reanchor(TimeSpan nextInputTimestamp) => Reset();
```

让后续输出从指定输入时间戳继续；已缓冲内容须先通过 Flush 交付。

**参数**

- `nextInputTimestamp`：后续首个输入帧的媒体时间戳。

### ChangeRate

```csharp
IReadOnlyList<AudioFrame> ChangeRate(double rate);
```

交付旧速率尾帧并切换到新速率，保持连续媒体时间轴。

**参数**

- `rate`：新的目标倍速。

**返回**：旧速率尚未交付的尾帧，所有权归调用方。
