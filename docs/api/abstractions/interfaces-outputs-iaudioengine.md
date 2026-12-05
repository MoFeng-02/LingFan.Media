---
title: "IAudioEngine"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Outputs/IAudioEngine.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IAudioEngine", "IsWarm", "Warmup", "WarmupAsync"]
lang: "en-US"
---
# IAudioEngine

Source: [`IAudioEngine.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Outputs/IAudioEngine.cs)

音频引擎（Infrastructure 级长期原生资源）。表示「进程内唯一、跨播放会话共享」的底层音频子系统连接，
与 `IAudioOutput`（Session 级、每次 `OpenAsync` 新建）严格分层。

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public interface IAudioEngine : IDisposable, IAsyncDisposable
```

## Remarks

**为什么需要这一层**：某些平台的音频子系统在进程内第一个音频流建立时会付出一次性冷启动开销（典型如 Windows WASAPI：首个 `IAudioClient.Initialize` 触发 audiodg.exe 拉起）。该开销的作用域是**操作系统音频引擎**而非某个播放会话，因此必须由一个长生命周期对象承担一次，而不是让每个 Session 反复支付。

**DI 生命周期**：**Singleton**。与 GPU 设备的分层范式一致——`ID3D11Device`/`VkDevice` 是 Singleton 共享，而 `SwapChain`/`RenderTarget` 是 Session 级；对应到音频：**引擎/设备端点句柄是 Singleton，`IAudioOutput` 是 Transient**。绝不可把 Session 状态对象（持有播放线程、缓冲区、音量）升为 Singleton。

**与 Session 的耦合度**：零。`IAudioOutput` 不引用本接口，也不依赖其内部原生对象；二者仅通过「操作系统音频引擎已处于热态」这一**进程级副作用**间接协作。多轨播放（N 个并发 Session）因此天然由 DI 各自 new/dispose，互不污染，也不需要手工引用计数。

**调用时机由 host 决定**：库只暴露能力，不代管「何时预热」。宿主应在启动画面/加载界面期调用 `WarmupAsync` 吸收冷启动成本；不调用则维持原行为（成本落在首次播放）。

**失败语义**：预热失败一律视为「未预热」，绝不能中断宿主启动，也不影响后续播放（正式播放路径仍会完整初始化音频）。

## Members

### IsWarm

```csharp
bool IsWarm { get; }
```

Whether the audio engine is in a hot state (preheating successful and long-term resources still active).

### Warmup

```csharp
void Warmup();
```

Synchronize preheat of the audio engine. Idempotent: Repeated calls return directly.

会阻塞调用线程直到冷启动完成（秒级），不要在 UI 线程调用；UI 宿主请用 `WarmupAsync`。

### WarmupAsync

```csharp
Task WarmupAsync(CancellationToken ct = default);
```

Asynchronous preheating of the audio engine. Idempotent: Repeated calls return directly (if prewarmed, the same ongoing operation is reused).

**Parameters**

- `ct`: Cancel token. Canceling only &lt;b&gt;aborts the wait&lt;/b&gt;; delivered native initializations will not be rolled back.

**Returns**: Tasks completed when warm-up is completed (or completed directly in the hot state); For failure semantics, see remarks (considered unwarmed, does not interrupt host startup).
