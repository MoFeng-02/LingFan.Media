# LingFan.Media.Avalonia.Android

Android binding bridge for Avalonia: injects a Vulkan device that the Avalonia compositor and the video pipeline share, so video frames reach the screen with no copy and no airspace hole.

## What it is

Avalonia normally creates its own Vulkan device. This package creates one instead and passes it to Avalonia through `VulkanOptions.CustomSharedDevice`, which means the compositor and the video pipeline are literally the same device — a decoded `VkImage` needs no handoff at all.

The public surface is a single call: `UseLingFanMediaAndroidVulkan(this AppBuilder)`.

## How to use it

In your `BuildAvaloniaApp()` — the method `AvaloniaMainActivity<TApp>` calls — chain it before `.UseSkia()`:

```csharp
public static AppBuilder BuildAvaloniaApp() =>
    AppBuilder.Configure<App>()
        .UseAndroid()
        .UseLingFanMediaAndroidVulkan()
        .UseSkia();
```

Register the matching renderer in your DI setup:

```csharp
services.AddLingFanMedia()
        .AddMediaCodec(options => options.EnableHardwareZeroCopy = true)
        .AddVulkanRenderer()
        .AddAAudioOutput();
```

## Design notes

- **`net10.0-android` only.** This project targets Android exclusively; it cannot be referenced from a portable project.
- **Same device is the whole point.** Sharing the device is what removes the last copy. If the device were separate, frames would have to go through a shared allocation.
- **AOT compatible.** No reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the Android zero-copy status.
