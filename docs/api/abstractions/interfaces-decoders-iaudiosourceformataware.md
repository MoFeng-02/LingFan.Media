---
title: "IAudioSourceFormatAware"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Decoders/IAudioSourceFormatAware.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IAudioSourceFormatAware", "SetSourceFormat"]
lang: "en-US"
---
# IAudioSourceFormatAware

Source: [`IAudioSourceFormatAware.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Decoders/IAudioSourceFormatAware.cs)

Source audio format-aware interface. Optional implementation: **Pass-through** audio decoder (does not decode itself, PCM already produced by the depackaging layer)
Receive the true PCM output format from the caller through this interface.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public interface IAudioSourceFormatAware
```

## Remarks

**动机**：`OutputSampleRate` / `OutputChannels`
是 MediaPlayer 初始化音频输出设备（WASAPI 以固定采样率开设备）的唯一依据。自带解码器上下文的后端（FFmpeg）
能从 codec context 直接得知源参数；**直通型**后端（MediaFoundation：SourceReader 内部完成解码，
解码器仅包装 PCM 字节）无从得知，必须由调用方注入解封装层解析出的真实格式，否则输出参数与媒体不符，
播放音高与节奏随之失真。

**不修改既有接口**（IAudioDecoder 等），由调用方 pattern matching（`is`）检测，
与 `IFramePoolAware{T}` 同一范式；AOT 安全（编译期确定类型，无反射）。

**调用时机**：必须在 `Initialize` 之后、
音频输出设备初始化与首次 `DecodeAsync` 之前调用。

**异步策略**：同步配置——纯内存赋值，无 I/O，不提供 async 重载。

## Members

### SetSourceFormat

```csharp
void SetSourceFormat(int sampleRate, int channels, SampleFormat sampleFormat);
```

Injection of the PCM output format tested by the depackaging layer.

**Parameters**

- `sampleRate`: Sampling rate (Hz), must be &gt; 0.
- `channels`: Number of channels, must be &gt; 0.
- `sampleFormat`: Sampling format.
