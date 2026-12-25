---
title: "IPlatformServices"
type: "interface"
namespace: "LingFan.Media.Platforms"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Platforms/IPlatformServices.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IPlatformServices", "Platform", "SupportsHardwareDecode", "SupportsGPUInterop"]
lang: "zh-CN"
---
# IPlatformServices

源码: [`IPlatformServices.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Platforms/IPlatformServices.cs)

描述平台已接入的硬件解码和 GPU 互操作路径。

## 声明

```csharp
namespace LingFan.Media.Platforms;

public interface IPlatformServices
```

## 备注

本接口仅提供能力查询，不创建解码器或 GPU 设备。具体实例由
`IVideoDecoderFactory`、`IVideoRendererFactory` 和
`IGpuDeviceContext` 管理，避免重复的设备所有权与初始化生命周期。

能力属性是平台级路径声明，不代表当前设备、会话配置或单帧结果。
会话是否实际使用硬解以 `IsHardwareAccelerated` 为准，
零拷贝路径在设备、渲染器或配置不满足条件时可回落到 CPU 拷贝。

## 成员

### Platform

```csharp
OSPlatform Platform { get; }
```

当前平台。

### SupportsHardwareDecode

```csharp
bool SupportsHardwareDecode { get; }
```

是否已接入硬件解码后端；不表示每个会话都实际使用硬解。

### SupportsGPUInterop

```csharp
bool SupportsGPUInterop { get; }
```

是否已接入解码输出到 GPU 渲染的互操作路径；不表示每一帧都走该路径。
