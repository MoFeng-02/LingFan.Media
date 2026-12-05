---
title: "GpuDeviceLostException"
type: "class"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Exceptions/GpuDeviceLostException.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["GpuDeviceLostException"]
lang: "en-US"
---
# GpuDeviceLostException

Source: [`GpuDeviceLostException.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Exceptions/GpuDeviceLostException.cs)

GPU device missing abnormalities (D3D11 `DXGI_ERROR_DEVICE_REMOVED`/`DEVICE_RESET`,
Vulkan `VK_ERROR_DEVICE_LOST`, etc.).

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public sealed class GpuDeviceLostException : Exception
```

## Remarks

**Causes**: Driver crash/reset (TDR), GPU removal (external graphics card removed), driver upgrade—the device and all its resources (texture/buffer/swap chain) permanently fail, and any subsequent calls will fail.

**Semantics**: When the renderer detects a missing device, it throws this exception, allowing the upper layer to distinguish between "failures recoverable by rebuilding the device" and "logical errors" by type.

**Recovery path**: Exceptions are thrown along the Present/Clear call chain to the session layer, the caller releases the currently playing session and rebuilds (reopenAsync -&gt; attach), and the renderer factory recreates the device.

**Neutrality**: BCL dependency only, without any graphical API specific types; diagnostic details (such as DeviceRemovedReason) are carried as message text. AOT compatibility: non-serialized construction.

## Members

### Constructor

```csharp
public GpuDeviceLostException()
    : base("GPU 设备已丢失，需释放并重建渲染会话。") { }

/// <summary>以指定消息初始化实例。</summary>
/// <param name="message">异常消息（应包含底层错误码与操作上下文）。</param>
public GpuDeviceLostException(string message) : base(message) { }

/// <summary>以指定消息与内部异常初始化实例。</summary>
/// <param name="message">异常消息。</param>
/// <param name="innerException">底层异常。</param>
public GpuDeviceLostException(string message, Exception innerException)
    : base(message, innerException) { }
```

Initialize the instance of the default message.
