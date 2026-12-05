---
title: "ServiceCollectionExtensions"
type: "class"
namespace: "LingFan.Media.Extensions"
source: "src/Infrastructure/LingFan.Media.Extensions/Registration/ServiceCollectionExtensions.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["ServiceCollectionExtensions", "AddLingFanMedia"]
lang: "en-US"
---
# ServiceCollectionExtensions

Source: [`ServiceCollectionExtensions.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Extensions/Registration/ServiceCollectionExtensions.cs)

DI registration main portal. Provides `AddLingFanMedia(IServiceCollection, Action{MediaOptions})` extension method to register core media services.

## Declaration

```csharp
namespace LingFan.Media.Extensions;

public static class ServiceCollectionExtensions
```

## Remarks

使用模式：

```csharp
services.AddLingFanMedia().AddFFmpeg().AddD3D11Renderer().AddWasapiOutput();
```

**生命周期模型**：

Infrastructure（Singleton）：无状态工厂 / 共享资源。

- `IMediaStreamFactory` -&gt; `MediaStreamFactory`（持有 `IHttpClientFactory`）

- `IMediaDemuxerFactory` -&gt; 由各后端 `AddXxx()` 经 TryAddEnumerable 集合注册（支持多后端并存回退）

- `IMediaPlayerFactory` -&gt; `BackendFallbackMediaPlayerFactory`（运行时回退调度；
同一实例同时以 `IBackendRegistry` 对外。核心组装工厂 `MediaPlayerFactory` 以 keyed `"composer"` 注册，供回退调度器选定后端组后建 Session）

Session（Transient）：仅注册 `IMediaPlayer`，内部组件由 Factory 手动 new 不走 DI。

**以下工厂由各子模块扩展方法注册（不在 AddLingFanMedia 中）**：

- `AddFFmpeg()` / `AddMediaFoundation()` / `AddVLCNative()` -&gt; 各以 TryAddEnumerable 集合注册
`IMediaDemuxerFactory` / `IVideoDecoderFactory` / `IAudioDecoderFactory` / `ISubtitleDecoderFactory`（可多后端并存，按注册顺序回退）

- `AddD3D11Renderer()` -&gt; `IVideoRendererFactory`

- `AddWasapiOutput()` / `AddAAudioOutput()` / `AddOpenSlesOutput()` / `AddAvAudioEngineOutput()` /
`AddCoreAudioOutput()` / `AddOpenALOutput()` -&gt; `IAudioOutputFactory`
（按平台选真实发声实现，均由 `LingFan.Media.Outputs` 提供；`AddSilentAudioOutput()` 则是丢弃采样的 NoOp）

此方法为同步配置，无 I/O、无异步。

## Members

### AddLingFanMedia

```csharp
public static MediaBuilder AddLingFanMedia(
    this IServiceCollection services,
    Action<MediaOptions>? configure = null);
```

Register the LingFan.Media core service (factory + player) and return `MediaBuilder` for chain registration.

Register for Infrastructure Lifetime (Singleton) services:

- `IMediaStreamFactory` -&gt; `MediaStreamFactory`

- `IFormatDetector` -&gt; `FormatDetector` (Lightweight probe format before rollback scheduler open)

- `ICodecRegistry` -&gt; `CodecRegistry` (static mapping table, pure memory)

- `IMediaPlayerFactory` -&gt; `BackendFallbackMediaPlayerFactory` (the same instance also uses `IBackendRegistry` externally);
Core assembly factory `MediaPlayerFactory` registered with keyed `"composer"`

- `IMediaDemuxerFactory` **Not registered here**: Registered by each backend `AddXxx()` via the TryAddEnumerable collection;
Open throw `MediaBackendUnsupportedException` when no backend is registered

Register for Session Lifetime (Transient) Player:

- `IMediaPlayer` (Create each parsing via Factory.Create())

Register `IHttpClientFactory`(`AddHttpClient()`) for `MediaStreamFactory` network flow connection pool management,
And configure the named client `"LingFanMedia"` and `"LingFanMedia_Insecure"` (both equipped with SSRF connection protection).

Register `IOptions<MediaOptions>` and `IOptions<MediaPlayerOptions>` (the latter propagates the host's default volume).

Log configuration is handled by the consumer-side app's Host (the Extensions layer only relies on `Logging.Abstractions`).

**Parameters**

- `services`: DI service collection.
- `configure`: Global media configuration callback (optional).

**Returns**: Media builder for chained calls `AddFFmpeg()` / `AddD3D11Renderer()`, etc.

### AddLingFanMedia

```csharp
public static MediaBuilder AddLingFanMedia(
    this IServiceCollection services,
    MediaOptions options);
```

Register the LingFan.Media core service and return `MediaBuilder` for chain registration.

**Parameters**

- `services`: DI service collection.
- `options`: Global media configuration.

**Returns**: Media builder for chained calls `AddFFmpeg()` / `AddD3D11Renderer()`, etc.
