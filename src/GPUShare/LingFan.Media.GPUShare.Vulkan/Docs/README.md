# LingFan.Media.GPUShare.Vulkan

Vulkan GPU interop primitives. YCbCr and NV12 sampling converters, device selection, and the shared-device provider contract.

## What it is

A low-level toolkit for the Vulkan render path:

- `VulkanYcbcrToRgbaConverter` — samples a YCbCr `VkImage` with a conversion, so no RGBA intermediate is needed.
- `VulkanNv12ToRgbaConverter` / `VulkanRgbaToRgbaConverter` — the fallback conversion paths.
- `VulkanDeviceSelector` — picks a physical device that can both decode and present.
- `IVulkanSharedDeviceProvider` / `VulkanSharedDeviceHandles` — how a shared `VkDevice` is handed between components.
- `VulkanNative` — the P/Invoke surface.

## How to use it

There is nothing to register. This is a support package used by the Vulkan renderer; reference it when you are writing Vulkan interop of your own.

```csharp
var (device, queueFamily) = VulkanDeviceSelector.SelectPhysicalDevice(instance, surface);
```

## Design notes

- **YCbCr conversion is the fast path.** Hardware decode output is sampled directly with `VkSamplerYcbcrConversion`, which avoids a conversion pass entirely.
- **Shared device, explicit handles.** `VulkanSharedDeviceHandles` carries the device, physical device, and queue family together, so no component has to guess.
- **AOT compatible.** `[LibraryImport]`, no reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the zero-copy matrix.
