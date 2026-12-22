---
title: "IPlatformServices"
type: "interface"
namespace: "LingFan.Media.Platforms"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Platforms/IPlatformServices.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IPlatformServices", "Platform", "SupportsHardwareDecode", "SupportsGPUInterop", "CreateHardwareDecoder", "GetGPUContext"]
lang: "zh-CN"
---
# IPlatformServices

源码: [`IPlatformServices.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Platforms/IPlatformServices.cs)

平台服务接口。为后端和渲染器提供平台底层支持。

## 声明

```csharp
namespace LingFan.Media.Platforms;

public interface IPlatformServices
```

## 备注

平台服务职责：

- 硬件解码桥接——将平台硬解输出（D3D11VA / VAAPI / VideoToolbox / MediaCodec）转换为 `IFrameResource`。
- GPU 资源跨 API 共享——如 D3D11 -&gt; Vulkan -&gt; OpenGL。
- 系统媒体 API 对接——如 Windows Media Foundation。
- 设备枚举——音频设备、显示设备。
- 电源管理——播放时阻止休眠。

范围：`CreateHardwareDecoder` 和 `GetGPUContext` 是未实现的工厂接缝（抛出 `NotSupportedException`）。
实际可用的硬解 / GPU 互操作由各平台后端提供（Windows D3D11VA、Linux VAAPI、macOS/iOS VideoToolbox、Android MediaCodec），不经本接口；
`SupportsHardwareDecode`/`SupportsGPUInterop` 表示相应后端路径已接入，与工厂接缝是否实现无关。
能力属性是平台级路径声明，不代表当前设备、会话配置或单帧结果：会话是否实际使用硬解以 `IsHardwareAccelerated` 为准，
零拷贝路径在设备、渲染器或配置不满足条件时可回落到 CPU 拷贝。

AOT 兼容：接口定义无反射，实现为 sealed 类。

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

是否支持硬件解码。表示当前平台已接入可用的硬件解码后端路径，不表示每个会话都实际使用硬解。

### SupportsGPUInterop

```csharp
bool SupportsGPUInterop { get; }
```

是否支持 GPU 互操作（跨 API 资源共享）。表示当前平台已接入解码输出到 GPU 渲染的零拷贝或共享资源路径，不表示具体设备或每一帧都走该路径。

### CreateHardwareDecoder

```csharp
IVideoDecoder? CreateHardwareDecoder(VideoCodec codec);
```

创建平台硬件解码器。

桩——抛出 `NotSupportedException`。
实际硬解由各平台后端提供（Windows D3D11VA、Linux VAAPI、macOS/iOS VideoToolbox、Android MediaCodec），不经本工厂创建。

**参数**

- `codec`：视频编解码器类型。

**返回**：硬件解码器实例（预留返回位；当前桩实现恒抛异常，不返回 null，见 remarks）。

### GetGPUContext

```csharp
object? GetGPUContext(GPUApiType type);
```

获取 GPU 上下文。

桩——抛出 `NotSupportedException`。
GPU 设备为 Singleton 共享，但 SwapChain / CommandQueue 是 Session 级。

**参数**

- `type`：GPU API 类型（D3D11 / Vulkan / Metal / OpenGL）。

**返回**：GPU 上下文对象（如 ID3D11Device / VkDevice / Metal 设备对象），运行时显式 cast，不用反射。
