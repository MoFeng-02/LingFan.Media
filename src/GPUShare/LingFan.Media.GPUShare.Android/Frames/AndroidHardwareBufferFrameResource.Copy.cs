using System.Runtime.InteropServices;

namespace LingFan.Media.GPUShare.Android;

/// <summary>AHB 独立缓冲复制；CPU 锁不可用时明确返回不支持。</summary>
public sealed unsafe partial class AndroidHardwareBufferFrameResource
{
    private const uint FormatR8G8B8A8Unorm = 1;
    private const int BytesPerPixelR8G8B8A8 = 4;
    private const ulong CpuReadRarely = 2;
    private const ulong CpuWriteRarely = 1UL << 5;
    private const ulong GpuSampledImage = 1UL << 8;

    /// <summary>分配同尺寸、同格式的独立 AHB，并在可锁定时逐行复制像素。</summary>
    /// <param name="copy">独立副本资源；失败时为 null。</param>
    /// <returns>成功创建独立副本时返回 true，否则返回 false。</returns>
    public bool TryCopy(out IFrameResource? copy)
    {
        copy = null;
        if (IsDisposed || _ahbHandle == IntPtr.Zero || Width <= 0 || Height <= 0 ||
            (nuint)Width > uint.MaxValue / BytesPerPixelR8G8B8A8 ||
            !TryMapFormat(Format, out uint format)) return false;
        var description = new AHardwareBufferDescription
        {
            Width = (uint)Width,
            Height = (uint)Height,
            Layers = 1,
            Format = format,
            Usage = CpuReadRarely | CpuWriteRarely | GpuSampledImage,
        };
        nint destination = nint.Zero;
        try
        {
            if (AHardwareBufferAllocate(&description, &destination) != 0 || destination == nint.Zero) return false;
            if (!CopyLockedBytes(destination)) return false;
            copy = new AndroidHardwareBufferFrameResource(destination, Width, Height, Format);
            return true;
        }
        finally
        {
            if (copy is null && destination != nint.Zero) AHardwareBufferRelease(destination);
        }
    }

    private static bool TryMapFormat(PixelFormat format, out uint nativeFormat)
    {
        switch (format)
        {
            case PixelFormat.RGBA32:
                nativeFormat = FormatR8G8B8A8Unorm;
                return true;
            default:
                nativeFormat = 0;
                return false;
        }
    }

    private bool CopyLockedBytes(nint destination)
    {
        if (AHardwareBufferLock(_ahbHandle, CpuReadRarely, -1, IntPtr.Zero, out void* source) != 0)
            return false;
        try
        {
            if (AHardwareBufferLock(destination, CpuWriteRarely, -1, IntPtr.Zero, out void* target) != 0)
                return false;
            try
            {
                // AHardwareBuffer_Desc.stride 的单位是像素：行字节距须按每像素字节数换算，
                // 直接当字节用会把行距算小四倍，既误判不足又会错读像素。
                int rowBytes = Width * BytesPerPixelR8G8B8A8;
                uint sourceRowBytes = DescriptionStride(_ahbHandle) * BytesPerPixelR8G8B8A8;
                uint destinationRowBytes = DescriptionStride(destination) * BytesPerPixelR8G8B8A8;
                if (sourceRowBytes < rowBytes || destinationRowBytes < rowBytes) return false;
                for (int y = 0; y < Height; y++)
                    new ReadOnlySpan<byte>((byte*)source + y * sourceRowBytes, rowBytes)
                        .CopyTo(new Span<byte>((byte*)target + y * destinationRowBytes, rowBytes));
                return true;
            }
            finally
            {
                AHardwareBufferUnlock(destination, IntPtr.Zero);
            }
        }
        finally
        {
            AHardwareBufferUnlock(_ahbHandle, IntPtr.Zero);
        }
    }

    private static uint DescriptionStride(nint buffer)
    {
        AHardwareBufferDescribe(buffer, out AHardwareBufferDescription description);
        return description.Stride;
    }

    /// <summary>与 NDK <c>AHardwareBuffer_Desc</c> 二进制兼容的描述结构。</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct AHardwareBufferDescription
    {
        internal uint Width;
        internal uint Height;
        internal uint Layers;
        internal uint Format;
        internal ulong Usage;
        internal uint Stride;
        internal uint Rfu0;
        internal ulong Rfu1;
    }

    [LibraryImport("libandroid.so", EntryPoint = "AHardwareBuffer_allocate")]
    private static partial int AHardwareBufferAllocate(AHardwareBufferDescription* description, nint* buffer);

    [LibraryImport("libandroid.so", EntryPoint = "AHardwareBuffer_describe")]
    private static partial void AHardwareBufferDescribe(nint buffer, out AHardwareBufferDescription description);

    [LibraryImport("libandroid.so", EntryPoint = "AHardwareBuffer_lock")]
    private static partial int AHardwareBufferLock(nint buffer, ulong usage, int fence, IntPtr rect, out void* virtualAddress);

    [LibraryImport("libandroid.so", EntryPoint = "AHardwareBuffer_unlock")]
    private static partial int AHardwareBufferUnlock(nint buffer, IntPtr fence);
}
