using System.Runtime.InteropServices;

namespace LingFan.Media.Apple.Shared;

/// <summary>
/// AppleRuntime 的 CoreVideo（像素缓冲/像素格式） 绑定分部。全量绑定约定（库名重定向/ABI/所有权）见 AppleMedia.cs 类头。
/// </summary>
public static unsafe partial class AppleRuntime
{
    /// <summary>CoreVideo 像素格式：32 位 BGRA（FourCharCode 'BGRA'）。</summary>
    public const uint kCVPixelFormatType_32BGRA = 0x42475241u;                 // 'BGRA'
    /// <summary>CoreVideo 像素格式：NV12 双平面 8-bit YCbCr，视频范围（FourCharCode '420v'）。</summary>
    public const uint kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange = 0x34323076u; // '420v' (NV12)
    /// <summary>CoreVideo 像素格式：NV12 双平面 8-bit YCbCr，全范围（FourCharCode '420f'）。</summary>
    public const uint kCVPixelFormatType_420YpCbCr8BiPlanarFullRange = 0x34323066u; // '420f' (NV12)
    /// <summary>CoreVideo 像素格式：I420 三平面 8-bit YCbCr（FourCharCode 'y420'）。</summary>
    public const uint kCVPixelFormatType_420YpCbCr8Planar = 0x79343230u;       // 'y420' (I420)
    /// <summary>CVPixelBufferLockBaseAddress 标志：只读锁定（允许共享读，不可写）。</summary>
    public const int kCVPixelBufferLock_ReadOnly = 0x00000001;
    /// <summary>CoreVideo：<c>CVPixelBufferLockBaseAddress</c>——锁定像素缓冲基址（CPU 访问前必须；与 Unlock 配对）。</summary>
    [LibraryImport("CoreVideo", EntryPoint = "CVPixelBufferLockBaseAddress")]
    public static partial int CVPixelBufferLockBaseAddress(nint pixelBuffer, nuint lockFlags);

    /// <summary>CoreVideo：<c>CVPixelBufferUnlockBaseAddress</c>——解锁像素缓冲基址（lockFlags 须与 Lock 一致）。</summary>
    [LibraryImport("CoreVideo", EntryPoint = "CVPixelBufferUnlockBaseAddress")]
    public static partial int CVPixelBufferUnlockBaseAddress(nint pixelBuffer, nuint lockFlags);

    /// <summary>CoreVideo：<c>CVPixelBufferGetWidth</c>——像素缓冲宽度（像素）。</summary>
    [LibraryImport("CoreVideo", EntryPoint = "CVPixelBufferGetWidth")]
    public static partial nuint CVPixelBufferGetWidth(nint pixelBuffer);

    /// <summary>CoreVideo：<c>CVPixelBufferGetHeight</c>——像素缓冲高度（像素）。</summary>
    [LibraryImport("CoreVideo", EntryPoint = "CVPixelBufferGetHeight")]
    public static partial nuint CVPixelBufferGetHeight(nint pixelBuffer);

    /// <summary>CoreVideo：<c>CVPixelBufferGetPixelFormatType</c>——像素格式 FourCharCode（kCVPixelFormatType_*）。</summary>
    [LibraryImport("CoreVideo", EntryPoint = "CVPixelBufferGetPixelFormatType")]
    public static partial uint CVPixelBufferGetPixelFormatType(nint pixelBuffer);

    /// <summary>CoreVideo：<c>CVPixelBufferGetPlaneCount</c>——平面数（非平面格式返回 0）。</summary>
    [LibraryImport("CoreVideo", EntryPoint = "CVPixelBufferGetPlaneCount")]
    public static partial nuint CVPixelBufferGetPlaneCount(nint pixelBuffer);

    /// <summary>CoreVideo：<c>CVPixelBufferIsPlanar</c>——是否平面布局（非 0 = 是）。</summary>
    [LibraryImport("CoreVideo", EntryPoint = "CVPixelBufferIsPlanar")]
    public static partial byte CVPixelBufferIsPlanar(nint pixelBuffer);

    /// <summary>CoreVideo：<c>CVPixelBufferGetBaseAddress</c>——非平面缓冲基址（须先 Lock；平面格式用 OfPlane 变体）。</summary>
    [LibraryImport("CoreVideo", EntryPoint = "CVPixelBufferGetBaseAddress")]
    public static partial nint CVPixelBufferGetBaseAddress(nint pixelBuffer);

    /// <summary>CoreVideo：<c>CVPixelBufferGetBaseAddressOfPlane</c>——指定平面基址（须先 Lock）。</summary>
    [LibraryImport("CoreVideo", EntryPoint = "CVPixelBufferGetBaseAddressOfPlane")]
    public static partial nint CVPixelBufferGetBaseAddressOfPlane(nint pixelBuffer, nuint planeIndex);

    /// <summary>CoreVideo：<c>CVPixelBufferGetBytesPerRow</c>——非平面缓冲每行字节数（含对齐填充）。</summary>
    [LibraryImport("CoreVideo", EntryPoint = "CVPixelBufferGetBytesPerRow")]
    public static partial nuint CVPixelBufferGetBytesPerRow(nint pixelBuffer);

    /// <summary>CoreVideo：<c>CVPixelBufferGetBytesPerRowOfPlane</c>——指定平面每行字节数（含对齐填充）。</summary>
    [LibraryImport("CoreVideo", EntryPoint = "CVPixelBufferGetBytesPerRowOfPlane")]
    public static partial nuint CVPixelBufferGetBytesPerRowOfPlane(nint pixelBuffer, nuint planeIndex);

    /// <summary>CoreVideo：<c>CVPixelBufferGetIOSurface</c>——取关联 IOSurface（借入引用；无则 0，GPU 互操作入口）。</summary>
    [LibraryImport("CoreVideo", EntryPoint = "CVPixelBufferGetIOSurface")]
    public static partial nint CVPixelBufferGetIOSurface(nint pixelBuffer);

    /// <summary>创建指定尺寸与像素格式的 CVPixelBuffer，返回 +1 引用。</summary>
    /// <param name="allocator">CFAllocator（kCFAllocatorDefault 传 Zero）。</param>
    /// <param name="width">像素宽度。</param>
    /// <param name="height">像素高度。</param>
    /// <param name="pixelFormatType">CoreVideo 像素格式 FourCC。</param>
    /// <param name="pixelBufferAttributes">像素缓冲属性字典（可空传 Zero）。</param>
    /// <param name="pixelBufferOut">输出 CVPixelBufferRef（+1，调用方 CFRelease）。</param>
    /// <returns>CVReturn（0 = 成功）。</returns>
    [LibraryImport("CoreVideo", EntryPoint = "CVPixelBufferCreate")]
    public static partial int CVPixelBufferCreate(nint allocator, nuint width, nuint height,
        uint pixelFormatType, nint pixelBufferAttributes, nint* pixelBufferOut);

    /// <summary>CoreVideo：<c>CVPixelBufferCreateWithIOSurface</c>——把已有 IOSurface 包装为 CVPixelBuffer（不复制存储，返回 +1 自有对象，调用方 CFRelease）。</summary>
    /// <param name="allocator">CFAllocator（kCFAllocatorDefault 传 Zero）。</param>
    /// <param name="ioSurface">IOSurfaceRef（借入；创建的像素缓冲内部 retain）。</param>
    /// <param name="pixelBufferAttributes">像素缓冲属性字典（可空传 Zero，像素格式与尺寸取自 IOSurface）。</param>
    /// <param name="pixelBuffer">输出 CVPixelBufferRef（+1，调用方 CFRelease）。</param>
    /// <returns>CVReturn（0 = 成功）。</returns>
    [LibraryImport("CoreVideo", EntryPoint = "CVPixelBufferCreateWithIOSurface")]
    public static partial int CVPixelBufferCreateWithIOSurface(nint allocator, nint ioSurface, nint pixelBufferAttributes, out nint pixelBuffer);
}
