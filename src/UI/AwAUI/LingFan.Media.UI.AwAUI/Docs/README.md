# LingFan.Media.UI.AwAUI

AwAUI integration for LingFan.Media: hands LingFan software video frames to an AwAUI `GpuViewport` through `GpuSurface`.

## What it provides

- `AwAuiVideoPresenter` — converts `VideoFrame` (software NV12) to an AwAUI `Bitmap` and publishes it with `GpuSurface.PresentSoftwareFallback`. Bind `presenter.Surface` to `GpuViewport.Surface` in an AwAUI page. `TryPresent` is safe to call from the playback pipeline thread; AwAUI applies its mailbox semantics and repaints the viewport.
- `Nv12FrameConverter` — BT.601 limited-range NV12 to RGBA8888 conversion into a preallocated `Bitmap`, invalidating the bitmap version so AwAUI's render caches pick up the new pixels.

## How to use it

```csharp
var presenter = new AwAuiVideoPresenter();
var viewport = new GpuViewport { Surface = presenter.Surface };
player.VideoFrameAvailable += frame => presenter.TryPresent(frame);
// Dispose the presenter when the page/player is torn down.
```

The presenter never takes ownership of `VideoFrame` instances; the player still returns or disposes them. Bitmaps are retained for two published generations before an older one is released, so an in-flight paint never reads freed pixels.

## Design notes

- **CPU fallback first.** This path is the software presentation route; GPU texture import (`GpuInteropFeature.ImportTexture` / `GpuSurface.Present` with `OnConsumed`) is the zero-copy follow-up.
- **AOT compatible.** No reflection or dynamic code.
- **No Airspace.** Presentation happens inside AwAUI's own composition through `GpuViewport`, so UI layers can overlay the video without native child-window clipping.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for platform validation status.
