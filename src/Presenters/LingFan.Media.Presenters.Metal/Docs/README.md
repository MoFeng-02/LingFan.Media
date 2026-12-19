# LingFan.Media.Presenters.Metal

The Metal presenter for macOS and iOS. Takes decoded frames and puts them on a `CAMetalLayer`.

## What it is

`AddMetalPresenter()` registers a Metal presenter and its `IGpuPresenterFactory`. It shares the `MTLDevice` from `AddMetalRenderer()` rather than creating its own.

## How to use it

```csharp
services.AddLingFanMedia()
        .AddApple()
        .AddMetalRenderer()
        .AddMetalPresenter()
        .AddCoreAudioOutput();   // macOS
```

## Design notes

- **Separate package.** Metal presentation pulls in the Apple interop surface, so it is kept out of the portable presenter packages. It shares only the render-target helpers from `LingFan.Media.Presenters.Shared`.
- **Layer, not window.** The presenter renders into a `CAMetalLayer` the host owns; it never creates a window.
- **Apple support is on hold.** The implementation exists but has not been validated on real hardware.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the platform status table.
