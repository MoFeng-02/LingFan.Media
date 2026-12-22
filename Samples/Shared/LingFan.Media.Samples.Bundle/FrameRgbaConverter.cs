using System.Runtime.CompilerServices;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Samples.Bundle;

/// <summary>
/// Converts a borrowed VideoFrame into an RGBA32 image.
/// </summary>
/// <remarks>
/// Software frames: BGRA32, RGBA32, RGB24, YUV420P, NV12 and NV21. GPU frames are read back to BGRA32.
/// YUV conversion uses a BT.601 limited-range integer approximation intended for visual preview and
/// sample effects; it is not a color reference for assertions.
/// </remarks>
public static class FrameRgbaConverter
{
    /// <summary>Attempts to convert a frame into a newly allocated image without retaining it.</summary>
    public static bool TryConvert(VideoFrame frame, out RgbaImage? image, out string? error)
    {
        image = null;
        error = null;
        if (frame.Resource is not SoftwareFrameResource && frame.Resource is not IGpuTextureResource)
        {
            error = "frame resource is null or unsupported";
            return false;
        }

        int w = frame.Resource.Width;
        int h = frame.Resource.Height;
        if (w <= 0 || h <= 0)
        {
            error = "non-positive frame size";
            return false;
        }
        var rgba = new byte[w * h * 4];
        if (!TryConvert(frame, rgba, out _, out _, out error)) return false;
        image = new RgbaImage(w, h, rgba);
        return true;
    }

    /// <summary>
    /// Attempts to convert a frame into a caller-supplied RGBA32 buffer, avoiding a per-frame allocation.
    /// The buffer must hold at least width * height * 4 bytes.
    /// </summary>
    public static bool TryConvert(VideoFrame frame, byte[] destination, out int width, out int height, out string? error)
    {
        width = 0;
        height = 0;
        error = null;
        try
        {
            if (frame.Resource is SoftwareFrameResource software)
                return TryConvertSoftware(software, destination, out width, out height, out error);
            if (frame.Resource is IGpuTextureResource gpu)
                return TryConvertGpu(gpu, destination, out width, out height, out error);
            error = "frame resource is null or unsupported";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool TryConvertSoftware(SoftwareFrameResource sfr, byte[] destination, out int width, out int height, out string? error)
    {
        width = sfr.Width;
        height = sfr.Height;
        error = null;
        int w = width;
        int h = height;
        if (w <= 0 || h <= 0)
        {
            error = "non-positive frame size";
            return false;
        }
        if (destination.Length < w * h * 4)
        {
            error = "destination buffer is too small";
            return false;
        }

        ReadOnlySpan<byte> data = sfr.Data.Span;
        switch (sfr.Format)
        {
            case PixelFormat.BGRA32:
                return TryFromBgra(data, w, h, sfr.Stride, destination, out error);
            case PixelFormat.RGBA32:
                return TryFromRgba(data, w, h, sfr.Stride, destination, out error);
            case PixelFormat.RGB24:
                return TryFromRgb24(data, w, h, sfr.Stride, destination, out error);
            case PixelFormat.YUV420P:
                if (data.Length < w * h + 2 * (w / 2) * (h / 2))
                {
                    error = "YUV420P buffer is too small";
                    return false;
                }
                Yuv420PToRgba(data, w, h, destination);
                return true;
            case PixelFormat.NV12:
            case PixelFormat.NV21:
                if (data.Length < w * h + w * h / 2)
                {
                    error = "semi-planar buffer is too small";
                    return false;
                }
                SemiPlanarToRgba(data, w, h, sfr.Format == PixelFormat.NV21, destination);
                return true;
            default:
                error = $"unsupported software pixel format {sfr.Format}";
                return false;
        }
    }

    private static bool TryConvertGpu(IGpuTextureResource gpu, byte[] destination, out int width, out int height, out string? error)
    {
        width = 0;
        height = 0;
        error = null;
        using GpuTextureReadback readback = gpu.ReadbackToCpu();
        if (readback.Format != PixelFormat.BGRA32)
        {
            error = $"unexpected readback format {readback.Format}";
            return false;
        }
        // Hardware textures may be padded (for example 1080 rows in a 1088-row texture);
        // crop to the frame dimensions reported by the resource.
        width = Math.Min(readback.Width, gpu.Width);
        height = Math.Min(readback.Height, gpu.Height);
        if (width <= 0 || height <= 0)
        {
            error = "readback has no visible pixels";
            return false;
        }
        if (destination.Length < width * height * 4)
        {
            error = "destination buffer is too small";
            return false;
        }
        return TryFromBgra(readback.Data.Span, width, height, readback.Stride, destination, out error);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool TryFromBgra(ReadOnlySpan<byte> data, int w, int h, int strideHint, byte[] destination, out string? error)
    {
        error = null;
        int stride = strideHint > 0 ? strideHint : w * 4;
        if (data.Length < (h - 1) * stride + w * 4)
        {
            error = "BGRA32 buffer is too small for the reported stride";
            return false;
        }
        for (int y = 0; y < h; y++)
        {
            ReadOnlySpan<byte> row = data.Slice(y * stride, w * 4);
            int o = y * w * 4;
            for (int x = 0; x < w; x++)
            {
                int si = x * 4;
                destination[o + x * 4] = row[si + 2];
                destination[o + x * 4 + 1] = row[si + 1];
                destination[o + x * 4 + 2] = row[si];
                destination[o + x * 4 + 3] = row[si + 3];
            }
        }
        return true;
    }

    private static bool TryFromRgba(ReadOnlySpan<byte> data, int w, int h, int strideHint, byte[] destination, out string? error)
    {
        error = null;
        int stride = strideHint > 0 ? strideHint : w * 4;
        if (data.Length < (h - 1) * stride + w * 4)
        {
            error = "RGBA32 buffer is too small for the reported stride";
            return false;
        }
        for (int y = 0; y < h; y++)
            data.Slice(y * stride, w * 4).CopyTo(destination.AsSpan(y * w * 4, w * 4));
        return true;
    }

    private static bool TryFromRgb24(ReadOnlySpan<byte> data, int w, int h, int strideHint, byte[] destination, out string? error)
    {
        error = null;
        int stride = strideHint > 0 ? strideHint : w * 3;
        if (data.Length < (h - 1) * stride + w * 3)
        {
            error = "RGB24 buffer is too small for the reported stride";
            return false;
        }
        for (int y = 0; y < h; y++)
        {
            ReadOnlySpan<byte> row = data.Slice(y * stride, w * 3);
            for (int x = 0; x < w; x++)
            {
                int o = (y * w + x) * 4;
                destination[o] = row[x * 3];
                destination[o + 1] = row[x * 3 + 1];
                destination[o + 2] = row[x * 3 + 2];
                destination[o + 3] = 255;
            }
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Yuv420PToRgba(ReadOnlySpan<byte> data, int w, int h, byte[] rgba)
    {
        int ySize = w * h;
        int uvSize = w * h / 4;
        ReadOnlySpan<byte> yp = data[..ySize];
        ReadOnlySpan<byte> up = data.Slice(ySize, uvSize);
        ReadOnlySpan<byte> vp = data.Slice(ySize + uvSize, uvSize);
        int halfW = w / 2;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int luma = yp[y * w + x];
                int ci = (y / 2) * halfW + (x / 2);
                int c = luma - 16;
                int d = up[ci] - 128;
                int e = vp[ci] - 128;
                int o = (y * w + x) * 4;
                rgba[o] = (byte)Clamp((298 * c + 409 * e + 128) >> 8);
                rgba[o + 1] = (byte)Clamp((298 * c - 100 * d - 208 * e + 128) >> 8);
                rgba[o + 2] = (byte)Clamp((298 * c + 516 * d + 128) >> 8);
                rgba[o + 3] = 255;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void SemiPlanarToRgba(ReadOnlySpan<byte> data, int w, int h, bool nv21, byte[] rgba)
    {
        int ySize = w * h;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int yi = y * w + x;
                int ui = ySize + (y / 2) * w + (x / 2) * 2;
                int u = data[ui];
                int v = data[ui + 1];
                if (nv21) (u, v) = (v, u);
                int c = data[yi] - 16;
                int d = u - 128;
                int e = v - 128;
                int o = yi * 4;
                rgba[o] = (byte)Clamp((298 * c + 409 * e + 128) >> 8);
                rgba[o + 1] = (byte)Clamp((298 * c - 100 * d - 208 * e + 128) >> 8);
                rgba[o + 2] = (byte)Clamp((298 * c + 516 * d + 128) >> 8);
                rgba[o + 3] = 255;
            }
        }
    }

    private static int Clamp(int value) => value < 0 ? 0 : value > 255 ? 255 : value;
}
