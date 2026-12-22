using System.Runtime.InteropServices;
using LingFan.Media.Abstractions;
using Vortice.D3DCompiler;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace LingFan.Media.GPUShare.D3D11;

/// <summary>
/// Describes one compute-shader stage that runs on an existing shared D3D11 device.
/// The shader reads up to eight inputs from <c>t0..t7</c> (sampled as float4) and writes one
/// BGRA8 output from <c>u0</c>; optional parameters are bound as a constant buffer at <c>b0</c>.
/// </summary>
public sealed record D3D11GpuStageDescriptor(string HlslSource, string EntryPoint)
{
    /// <summary>Compute shader profile used to compile <see cref="HlslSource"/>.</summary>
    public string Profile { get; init; } = "cs_5_0";

    /// <summary>Thread group width used to size the dispatch.</summary>
    public int ThreadGroupX { get; init; } = 8;

    /// <summary>Thread group height used to size the dispatch.</summary>
    public int ThreadGroupY { get; init; } = 8;
}

/// <summary>
/// Reusable D3D11 GPU frame stage: runs a compute shader over GPU texture resources on the device
/// shared through <see cref="IGpuDeviceContext"/>, without creating a second device or copying frames
/// through CPU memory. NV12 inputs are converted to BGRA32 on the GPU by <see cref="D3D11Nv12ToRgbaConverter"/>;
/// BGRA32/RGBA32 inputs are sampled directly. Output is a caller-owned BGRA32 <see cref="IGpuTextureResource"/>
/// created by <see cref="TryCreateOutput"/> and may be fed into another stage or read back explicitly.
/// </summary>
/// <remarks>
/// <para>Calls are synchronous native GPU submissions and must be serialized by the caller on the shared
/// immediate context; the processor is not thread-safe.</para>
/// <para>No CPU readback happens inside the processor. <see cref="TryProcess(IGpuTextureResource, ReadOnlySpan{byte}, IGpuTextureResource, out string?)"/>
/// only submits work; consumers decide when to read back (for example at an encoder boundary) or pass the
/// output texture to another GPU stage.</para>
/// </remarks>
public sealed partial class D3D11GpuFrameProcessor : IDisposable
{
    private const int MaxInputs = 8;
    private D3D11Nv12ToRgbaConverter? _converter;
    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private ID3D11ComputeShader? _shader;
    private ID3D11Buffer? _constants;
    private ID3D11Texture2D? _staging;
    private int _stagingWidth;
    private int _stagingHeight;
    private byte[] _constantBytes = Array.Empty<byte>();
    private D3D11GpuStageDescriptor? _descriptor;
    private bool _disposed;

    private D3D11GpuFrameProcessor(IGpuDeviceContext gpuContext, D3D11GpuStageDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(gpuContext);
        ArgumentNullException.ThrowIfNull(descriptor);
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("D3D11 GPU stages require Windows.");
        if (gpuContext.ApiType != GPUApiType.D3D11)
            throw new NotSupportedException($"D3D11 GPU stages require a D3D11 device context; got {gpuContext.ApiType}.");
        if (string.IsNullOrWhiteSpace(descriptor.HlslSource) || string.IsNullOrWhiteSpace(descriptor.EntryPoint))
            throw new ArgumentException("The stage descriptor requires HLSL source and an entry point.", nameof(descriptor));
        if (descriptor.ThreadGroupX < 1 || descriptor.ThreadGroupY < 1)
            throw new ArgumentOutOfRangeException(nameof(descriptor), "Thread group dimensions must be positive.");

        IntPtr deviceHandle = gpuContext.DeviceHandle;
        IntPtr contextHandle = gpuContext.ContextHandle;
        if (deviceHandle == IntPtr.Zero || contextHandle == IntPtr.Zero)
            throw new InvalidOperationException("The D3D11 device context is not initialized.");

        _descriptor = descriptor;
        try
        {
            _converter = new D3D11Nv12ToRgbaConverter(deviceHandle, contextHandle);
            _device = new ID3D11Device(deviceHandle);
            _context = new ID3D11DeviceContext(contextHandle);
            ReadOnlyMemory<byte> blob = Compiler.Compile(descriptor.HlslSource, descriptor.EntryPoint,
                "LingFanMedia.GpuStage", descriptor.Profile, ShaderFlags.OptimizationLevel3, EffectFlags.None);
            _shader = _device.CreateComputeShader(blob.Span, null!);
        }
        catch
        {
            _shader?.Dispose();
            _shader = null;
            _converter?.Dispose();
            _converter = null;
            _device = null;
            _context = null;
            throw;
        }
    }

    /// <summary>Whether the stage is ready to submit work.</summary>
    public bool IsAvailable => !_disposed && _shader is not null && _converter is not null;

    /// <summary>GPU API implemented by this stage.</summary>
    public GPUApiType ApiType => GPUApiType.D3D11;

    /// <summary>
    /// Creates a stage over an initialized D3D11 device context. Returns false with a reason when the
    /// platform, device or shader compilation is unavailable instead of throwing.
    /// </summary>
    public static bool TryCreate(IGpuDeviceContext gpuContext, D3D11GpuStageDescriptor descriptor,
        out D3D11GpuFrameProcessor? processor, out string? error)
    {
        processor = null;
        error = null;
        try
        {
            processor = new D3D11GpuFrameProcessor(gpuContext, descriptor);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Releases the shader, converter and parameter buffer; the shared device is not owned.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _staging?.Dispose();
        _staging = null;
        _constants?.Dispose();
        _constants = null;
        _shader?.Dispose();
        _shader = null;
        _converter?.Dispose();
        _converter = null;
        _device = null;
        _context = null;
        _descriptor = null;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CloseHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);
}
