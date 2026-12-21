# LingFan.Media.UI.Avalonia.Android

Android binding bridge for Avalonia: injects a Vulkan device that the Avalonia compositor and the video pipeline share, so video frames reach the screen with no copy and no airspace hole.

## What it is

Avalonia normally creates its own Vulkan device. This package creates one instead and passes it to Avalonia through the custom shared device option, which means the compositor and the video pipeline are literally the same device — a decoded image needs no handoff at all.

The public surface is a single call: `UseLingFanMediaAndroidVulkan(this AppBuilder)`.

## How to use it

In your `BuildAvaloniaApp()` — the method `AvaloniaMainActivity<TApp>` calls — chain it before `.UseSkia()`. It must run before Avalonia initialises, because the shared device option only takes effect at the app builder stage:

```csharp
public static AppBuilder BuildAvaloniaApp() =>
    AppBuilder.Configure<App>()
        .UseAndroid()
        .UseLingFanMediaAndroidVulkan()
        .UseSkia();
```

That call creates the shared Vulkan instance and device, hands it to the compositor, and sets the Android rendering mode to Vulkan first with EGL and software behind it. You do not configure the rendering mode yourself.

Register the provider and the renderer in DI:

```csharp
services.AddSingleton<IVulkanSharedDeviceProvider>(VulkanSharedDeviceBootstrap.Instance);

services.AddLingFanMedia()
        .AddMediaCodec(options => options.EnableHardwareZeroCopy = true)
        .AddVulkanRenderer()
        .AddAAudioOutput()
        .AddAvaloniaControls()
        .AddCompositionRenderer()
        .AddSkiaPresenter();
```

Then hand the same device to the renderer factory. This must happen before the renderer is first used — afterwards the factory throws:

```csharp
var provider = services.BuildServiceProvider();

var shared = provider.GetRequiredService<IVulkanSharedDeviceProvider>().GetSharedDevice();
provider.GetRequiredService<VulkanRendererFactory>()
        .UseExternalDevice(shared.InstanceHandle, shared.PhysicalDeviceHandle,
                           shared.DeviceHandle, shared.GraphicsQueueFamilyIndex);
```

Skipping this step leaves the compositor and the video pipeline on separate devices, and the GPU zero-copy chain is unavailable.

## Design notes

- **`net10.0-android` only.** This project targets Android exclusively; it cannot be referenced from a portable project.
- **Same device is the whole point.** Sharing the device is what removes the last copy. With separate devices, frames would have to travel through a shared allocation.
- **Failure is explicit.** Creating the shared device throws when no usable Vulkan implementation is present rather than degrading silently. Wrap the bootstrap call yourself if you want to keep the EGL and software fallbacks alive.
- **Device-loss recovery is not implemented** on the shared device adapter.
- **Hardware buffer extensions may be absent.** When they are missing the zero-copy path is unavailable, and the package logs a warning.
- **AOT compatible.** No reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the Android zero-copy status.
