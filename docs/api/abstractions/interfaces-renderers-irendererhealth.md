---
title: "IRendererHealth"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Renderers/IRendererHealth.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IRendererHealth", "Unhealthy"]
lang: "en-US"
---
# IRendererHealth

Source: [`IRendererHealth.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Renderers/IRendererHealth.cs)

Renderer runtime health notification contract.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public interface IRendererHealth
```

## Remarks

**Purpose**: The renderer may succeed at `Attach` but cannot output during runtime (e.g., Composition compositor fails to import cross-device textures). If the game remains silent and blank without backtracking, the host will lose the available path to eject the artwork. The renderer implementing this interface triggers `Unhealthy` on persistent failures, allowing the host to remove the renderer from the candidate chain and rebuild the fallback chain (e.g., Composition -&gt; Skia).

**Decoupling**: Defined in Abstractions, the UI layer (VideoView) subscribes only by contract and does not reference specific renderer types.

**Trigger Condition**: This event is a **single** signal—the same instance can be triggered at most once. The implementation requires atomic gates to prevent pipeline threads and UI threads from triggering concurrently and repeatedly. The threshold for "consecutive failures" is self-defined by the implementation; the contract only requires the criterion to be **consecutive** failures rather than cumulative failures, and the threshold is greater than or equal to 1: a single sudden failure should not be abandoned outright.

**No Recovery Channel**: This contract does not provide "recovery of health" notifications. After receiving it, the host should remove the instance along with its factory type from the candidate chain and roll back to the next renderer; The same instance will not be restored to availability through this contract, nor can it be re-enabled.

**AOT Compatible**: Declare only events, no reflections.

## Members

### Unhealthy

```csharp
event Action? Unhealthy;
```

Triggered once when the renderer runtime is unhealthy (continuous failure to render).
Triggered by the renderer in the pipeline thread; The host must switch back to UI thread processing (rebuild the fallback chain) to avoid cross-thread control operations.
