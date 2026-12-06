# LingFan.Media.GPUShare.EGL

EGL interop for Linux: importing `dma_buf` file descriptors as EGL images, so hardware-decoded frames reach a GL renderer without a CPU copy.

## What it is

- `EglDmaBufImport` — creates an `EGLImage` from a `dma_buf` fd plus its DRM format modifier and plane layout.
- `EglNative` — the P/Invoke surface for `libEGL`.

This is the piece that makes the VAAPI-to-OpenGL zero-copy path work: the decoder exports a `dma_buf`, and this package turns it into something GL can sample.

## How to use it

There is nothing to register. This is a support package used by the OpenGL renderer; reference it when you are writing EGL interop of your own.

```csharp
if (!EglDmaBufImport.IsEglDmaBufImportAvailable())
{
    return;   // driver does not expose EGL_EXT_image_dma_buf_import
}

var image = EglDmaBufImport.EglCreateImageKHR(display, context, target, clientBuffer, attribs);
EglDmaBufImport.GlEGLImageTargetTexture2DOES(glTextureTarget, image);
```

## Design notes

- **Linux only.** `dma_buf` is a Linux kernel concept; on other platforms this package is inert.
- **Modifier-aware.** DRM format modifiers are passed through, which is what tiled and compressed GPU layouts require.
- **AOT compatible.** `[LibraryImport]`, no reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the Linux zero-copy path.
