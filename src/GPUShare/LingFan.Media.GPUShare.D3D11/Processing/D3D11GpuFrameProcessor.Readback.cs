using LingFan.Media.Abstractions;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace LingFan.Media.GPUShare.D3D11;

// Explicit CPU readback of a BGRA32 output texture as tightly packed RGBA bytes.
public sealed partial class D3D11GpuFrameProcessor
{
    /// <summary>
    /// Reads a BGRA32 output texture created by <see cref="TryCreateOutput"/> back to CPU memory as
    /// tightly packed RGBA bytes. This is the explicit CPU boundary; it performs a staging copy and a
    /// channel-order swap and should only be called when a consumer needs CPU pixels.
    /// </summary>
    public bool TryReadbackRgba(IGpuTextureResource resource, byte[] destination, int width, int height, out string? error)
    {
        error = null;
        if (_disposed || _device is null || _context is null)
        {
            error = "The GPU stage is not available.";
            return false;
        }
        if (resource is not D3D11StandaloneTextureResource target || target.Format != PixelFormat.BGRA32)
        {
            error = "Readback requires a BGRA32 D3D11 texture resource created by TryCreateOutput.";
            return false;
        }
        if (target.Width != width || target.Height != height || destination.Length < width * height * 4)
        {
            error = "Readback destination does not match the texture dimensions.";
            return false;
        }
        IntPtr texturePointer = target.NativeTextureHandle;
        if (texturePointer == IntPtr.Zero)
        {
            error = "The texture is released.";
            return false;
        }
        try
        {
            EnsureStaging(width, height);
            _context.CopyResource(_staging!, new ID3D11Texture2D(texturePointer));
            MappedSubresource mapped = _context.Map(_staging!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                unsafe
                {
                    byte* source = (byte*)mapped.DataPointer;
                    int pitch = (int)mapped.RowPitch;
                    int rowBytes = width * 4;
                    for (int y = 0; y < height; y++)
                    {
                        byte* row = source + y * pitch;
                        int offset = y * rowBytes;
                        for (int x = 0; x < width; x++)
                        {
                            int s = x * 4;
                            destination[offset + s] = row[s + 2];
                            destination[offset + s + 1] = row[s + 1];
                            destination[offset + s + 2] = row[s];
                            destination[offset + s + 3] = row[s + 3];
                        }
                    }
                }
            }
            finally
            {
                _context.Unmap(_staging!, 0);
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private void EnsureStaging(int width, int height)
    {
        if (_staging is not null && _stagingWidth == width && _stagingHeight == height) return;
        _staging?.Dispose();
        var description = new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
            MiscFlags = ResourceOptionFlags.None,
        };
        _staging = _device!.CreateTexture2D(description);
        _stagingWidth = width;
        _stagingHeight = height;
    }
}
