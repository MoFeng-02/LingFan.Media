using System.Runtime.InteropServices;
using LingFan.Media.Abstractions;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace LingFan.Media.GPUShare.D3D11;

// Stage submission, output texture creation and constant-buffer management.
public sealed partial class D3D11GpuFrameProcessor
{
    /// <summary>Creates a BGRA32 output texture resource on the shared device for use with <see cref="TryProcess(IGpuTextureResource, ReadOnlySpan{byte}, IGpuTextureResource, out string?)"/>.</summary>
    public bool TryCreateOutput(int width, int height, out IGpuTextureResource? output, out string? error)
    {
        output = null;
        error = null;
        if (_disposed)
        {
            error = "The GPU stage is disposed.";
            return false;
        }
        if (width <= 0 || height <= 0)
        {
            error = "Output dimensions must be positive.";
            return false;
        }
        try
        {
            var description = new Texture2DDescription
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.UnorderedAccess | BindFlags.ShaderResource,
                CPUAccessFlags = CpuAccessFlags.None,
                MiscFlags = ResourceOptionFlags.None,
            };
            ID3D11Texture2D texture = _device!.CreateTexture2D(description);
            // Ownership of the created reference transfers to the frame resource.
            output = new D3D11StandaloneTextureResource(texture.NativePointer, width, height, PixelFormat.BGRA32);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Runs the stage over one input frame into a caller-owned output texture.</summary>
    public bool TryProcess(IGpuTextureResource input, ReadOnlySpan<byte> parameters, IGpuTextureResource output, out string? error)
    {
        ArgumentNullException.ThrowIfNull(input);
        return TryProcess(new[] { input }, parameters, output, out error);
    }

    /// <summary>
    /// Runs the stage over one or more same-sized inputs into a caller-owned output texture. The
    /// parameters span must be empty or a multiple of 16 bytes and is bound as the constant buffer at b0.
    /// </summary>
    public bool TryProcess(IReadOnlyList<IGpuTextureResource> inputs, ReadOnlySpan<byte> parameters,
        IGpuTextureResource output, out string? error)
    {
        error = null;
        if (_disposed || _shader is null || _device is null || _context is null || _converter is null || _descriptor is null)
        {
            error = "The GPU stage is not available.";
            return false;
        }
        if (inputs is null || inputs.Count == 0)
        {
            error = "At least one input frame is required.";
            return false;
        }
        if (inputs.Count > MaxInputs)
        {
            error = $"At most {MaxInputs} input frames are supported.";
            return false;
        }
        if ((parameters.Length & 15) != 0)
        {
            error = "The parameter buffer length must be a multiple of 16 bytes.";
            return false;
        }
        if (output is not D3D11StandaloneTextureResource target || target.Format != PixelFormat.BGRA32)
        {
            error = "The output must be a BGRA32 D3D11 texture resource created by TryCreateOutput.";
            return false;
        }
        IntPtr outputPointer = target.NativeTextureHandle;
        if (outputPointer == IntPtr.Zero)
        {
            error = "The output texture is released.";
            return false;
        }
        int width = target.Width;
        int height = target.Height;
        var views = new ID3D11ShaderResourceView?[inputs.Count];
        var converted = new List<IntPtr>(inputs.Count);
        ID3D11UnorderedAccessView? unorderedAccessView = null;
        try
        {
            for (int i = 0; i < inputs.Count; i++)
            {
                IGpuTextureResource input = inputs[i];
                if (input.ApiType != GPUApiType.D3D11)
                {
                    error = $"Input {i} is not a D3D11 texture resource.";
                    return false;
                }
                if (input.Width != width || input.Height != height)
                {
                    error = $"Input {i} size {input.Width}x{input.Height} differs from the output size {width}x{height}.";
                    return false;
                }
                IntPtr texturePointer = input.NativeTextureHandle;
                if (texturePointer == IntPtr.Zero)
                {
                    error = $"Input {i} texture handle is null.";
                    return false;
                }
                if (input.Format == PixelFormat.NV12)
                {
                    if (!_converter.TryConvert(texturePointer, input.SubresourceIndex, width, height,
                            out IntPtr sharedHandle, out IntPtr rgbaTexture, out Exception? failure) || rgbaTexture == IntPtr.Zero)
                    {
                        if (sharedHandle != IntPtr.Zero) CloseHandle(sharedHandle);
                        if (rgbaTexture != IntPtr.Zero) Marshal.Release(rgbaTexture);
                        error = $"Input {i} NV12 conversion failed: {failure?.Message ?? "unknown error"}";
                        return false;
                    }
                    if (sharedHandle != IntPtr.Zero) CloseHandle(sharedHandle);
                    converted.Add(rgbaTexture);
                    views[i] = _device.CreateShaderResourceView(new ID3D11Texture2D(rgbaTexture), null);
                }
                else if (input.Format == PixelFormat.BGRA32 || input.Format == PixelFormat.RGBA32)
                {
                    views[i] = _device.CreateShaderResourceView(new ID3D11Texture2D(texturePointer), null);
                }
                else
                {
                    error = $"Input {i} format {input.Format} is not supported by the D3D11 GPU stage.";
                    return false;
                }
            }

            EnsureConstants(parameters);
            unorderedAccessView = _device.CreateUnorderedAccessView(new ID3D11Texture2D(outputPointer), null);
            _context.CSSetShader(_shader);
            _context.CSSetConstantBuffer(0, _constants);
            for (int i = 0; i < views.Length; i++)
                _context.CSSetShaderResource((uint)i, views[i]);
            _context.CSSetUnorderedAccessView(0, unorderedAccessView);
            _context.Dispatch((uint)((width + _descriptor.ThreadGroupX - 1) / _descriptor.ThreadGroupX),
                (uint)((height + _descriptor.ThreadGroupY - 1) / _descriptor.ThreadGroupY), 1);
            for (int i = 0; i < views.Length; i++)
                _context.CSSetShaderResource((uint)i, null!);
            _context.CSSetUnorderedAccessView(0, null!);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            for (int i = 0; i < views.Length; i++) views[i]?.Dispose();
            unorderedAccessView?.Dispose();
            foreach (IntPtr pointer in converted) Marshal.Release(pointer);
        }
    }

    private void EnsureConstants(ReadOnlySpan<byte> parameters)
    {
        if (parameters.Length == 0)
        {
            if (_constants is not null)
            {
                _constants.Dispose();
                _constants = null;
                _constantBytes = Array.Empty<byte>();
            }
            return;
        }
        if (_constants is not null && parameters.SequenceEqual(_constantBytes)) return;
        byte[] data = parameters.ToArray();
        ID3D11Buffer buffer = _device!.CreateBuffer(data, BindFlags.ConstantBuffer, ResourceUsage.Default,
            CpuAccessFlags.None, ResourceOptionFlags.None, 0, 0);
        _constants?.Dispose();
        _constants = buffer;
        _constantBytes = data;
    }
}
