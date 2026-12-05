---
title: "SharedGpuAdapterIdentity"
type: "class"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Models/Gpu/SharedGpuSyncModel.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["SharedGpuAdapterIdentity", "Unknown", "DeviceUuid", "DeviceLuid", "MatchesDeviceUuid", "MatchesDeviceLuid"]
lang: "en-US"
---
# SharedGpuAdapterIdentity

Source: [`SharedGpuSyncModel.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Models/Gpu/SharedGpuSyncModel.cs)

Target GPU adapter identity (neutral value object). Provided by the consumer (host compositor) for producers to choose **the same physical device**.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public sealed class SharedGpuAdapterIdentity
```

## Remarks

**为什么需要它**：跨设备共享纹理的导入要求生产者与合成器位于同一物理 GPU（多 GPU 机器上尤为关键）。生产者若自行按偏好评分选设备，可能选中与合成器不同的适配器，导致导入失败或静默黑屏。消费方把自身适配器身份透传给工厂，生产者据此优选匹配设备，无法匹配时应抛 `NotSupportedException` 让调用方干净回退。

**字段来源**：`DeviceUuid` 对应 Vulkan `VkPhysicalDeviceIDProperties.deviceUUID`（16 字节）；`DeviceLuid` 对应 DXGI 适配器 LUID（8 字节）。宿主可能只提供其中之一，甚至都不提供（此时生产者按自身偏好选择）。

## Members

### new

```csharp
public static SharedGpuAdapterIdentity Unknown { get; } = new(default, default);
```

Identity unknown (host did not provide any identifier). Producers should select equipment according to their own preferences.

### Constructor

```csharp
public SharedGpuAdapterIdentity(ReadOnlyMemory<byte> deviceUuid, ReadOnlyMemory<byte> deviceLuid);
```

Initialize a new instance of `SharedGpuAdapterIdentity`.

**Parameters**

- `deviceUuid`: Vulkan physical device UUID (16 bytes); Unknown time-pass &lt;see langword="default"/&gt;.
- `deviceLuid`: DXGI adapter LUID (8 bytes); Unknown time-pass &lt;see langword="default"/&gt;.

### DeviceUuid

```csharp
public ReadOnlyMemory<byte> DeviceUuid { get; }
```

Vulkan physical device UUID (16 bytes). Lengths not 16 are considered unprovided.

### DeviceLuid

```csharp
public ReadOnlyMemory<byte> DeviceLuid { get; }
```

DXGI adapter LUID (8 bytes). Length not 8 is considered not provided.

### 16

```csharp
public bool HasDeviceUuid => DeviceUuid.Length == 16;
```

Whether available Vulkan device UUIDs are provided.

### 8

```csharp
public bool HasDeviceLuid => DeviceLuid.Length == 8;
```

Whether available DXGI adapter LUIDs are provided.

### HasDeviceLuid

```csharp
public bool IsUnknown => !HasDeviceUuid && !HasDeviceLuid;
```

Whether no identification was provided.

### MatchesDeviceUuid

```csharp
public bool MatchesDeviceUuid(ReadOnlySpan<byte> candidate)
    => HasDeviceUuid && candidate.Length == 16 && DeviceUuid.Span.SequenceEqual(candidate);
```

Determine whether the given 16-byte UUID matches the identity.

**Parameters**

- `candidate`: Candidate device UUID.

**Returns**: Returns `false` if the identity does not provide a UUID (caller should consider it "unconfirmed" rather than "mismatch").

### MatchesDeviceLuid

```csharp
public bool MatchesDeviceLuid(ReadOnlySpan<byte> candidate)
    => HasDeviceLuid && candidate.Length == 8 && DeviceLuid.Span.SequenceEqual(candidate);
```

Determine whether the given 8-byte LUID matches the identity.

**Parameters**

- `candidate`: Candidate adapter LUID.

**Returns**: Returns `false` if the identity does not provide a LUID.
