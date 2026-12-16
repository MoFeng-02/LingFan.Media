using System.Runtime.InteropServices;

namespace LingFan.Media.Apple.Shared;

/// <summary>
/// CoreFoundation / Metal / CoreVideo 原生绑定与 MTL 结构类型（ABI 逐字段映射）。
/// </summary>
public static unsafe partial class AppleRuntime
{
    // CoreFoundation 引用计数（IOSurface / CVPixelBuffer 等 CF 类型）

    /// <summary>CF 引用计数 +1（IOSurface / CVPixelBuffer 等 CF 类型；+1 返回的对象切勿再 retain）。</summary>
    /// <param name="cf">CF 对象指针。</param>
    [LibraryImport("CoreFoundation", EntryPoint = "CFRetain")]
    public static partial nint CFRetain(nint cf);

    /// <summary>CF 引用计数 -1（与 CFRetain / +1 所有权一一配对；传入 Zero 会崩溃，调用方须先判空）。</summary>
    /// <param name="cf">CF 对象指针。</param>
    [LibraryImport("CoreFoundation", EntryPoint = "CFRelease")]
    public static partial void CFRelease(nint cf);

    // Metal C 函数（Metal.framework）

    /// <summary>取得系统默认 Metal 设备（按 Cocoa 规则返回 +1，调用方负责一次 release；无 Metal 设备返回 Zero）。</summary>
    [LibraryImport("Metal", EntryPoint = "MTLCreateSystemDefaultDevice")]
    public static partial nint MTLCreateSystemDefaultDevice();
    // CoreVideo 与 Metal 之间零拷贝桥（CVMetalTextureCache）

    /// <summary>CVMetalTextureCacheCreate——创建 IOSurface->MTLTexture 映射缓存（返回 +1 cache）。</summary>
    /// <param name="allocator">CFAllocator（kCFAllocatorDefault 传 Zero）。</param>
    /// <param name="cacheAttributes">缓存属性字典（可空传 Zero）。</param>
    /// <param name="metalDevice">MTLDevice*。</param>
    /// <param name="textureAttributes">纹理属性字典（可空传 Zero）。</param>
    /// <param name="cacheOut">输出 CVMetalTextureCacheRef（+1，调用方 CFRelease）。</param>
    /// <returns>CVReturn（0 = 成功）。</returns>
    [LibraryImport("CoreVideo", EntryPoint = "CVMetalTextureCacheCreate")]
    public static partial int CVMetalTextureCacheCreate(nint allocator, nint cacheAttributes,
        nint metalDevice, nint textureAttributes, out nint cacheOut);

    /// <summary>CVMetalTextureCacheCreateTextureFromImage——把 CVPixelBuffer 的一个平面零拷贝映射为 MTLTexture。</summary>
    /// <param name="allocator">CFAllocator（kCFAllocatorDefault 传 Zero；不得传 kCFAllocatorNull，CoreVideo 内部需用该分配器分配映射元数据，空分配器会使其失败并中止进程）。</param>
    /// <param name="textureCache">CVMetalTextureCacheRef。</param>
    /// <param name="sourceImage">CVImageBufferRef（必须是真正的 CVPixelBufferRef；裸 IOSurfaceRef 返回 kCVReturnInvalidArgument，须先用 CVPixelBufferCreateWithIOSurface 包装）。</param>
    /// <param name="textureAttributes">纹理属性字典（可空传 Zero）。</param>
    /// <param name="pixelFormat">MTLPixelFormat（平面0 NV12=R8Unorm，平面1=RG8Unorm）。</param>
    /// <param name="width">该平面宽（像素）。</param>
    /// <param name="height">该平面高（像素）。</param>
    /// <param name="planeIndex">平面索引。</param>
    /// <param name="textureOut">输出 CVMetalTextureRef（+1，调用方 CFRelease）。</param>
    /// <returns>CVReturn（0 = 成功）。</returns>
    [LibraryImport("CoreVideo", EntryPoint = "CVMetalTextureCacheCreateTextureFromImage")]
    public static partial int CVMetalTextureCacheCreateTextureFromImage(nint allocator, nint textureCache,
        nint sourceImage, nint textureAttributes, nuint pixelFormat, nuint width, nuint height,
        nuint planeIndex, out nint textureOut);

    /// <summary>CVMetalTextureGetTexture——从 CVMetalTexture 包装取 MTLTexture*（借入引用，生命周期随包装）。</summary>
    /// <param name="image">CVMetalTextureRef。</param>
    /// <returns>MTLTexture*（借入；需长期持有则 objc_retain）。</returns>
    [LibraryImport("CoreVideo", EntryPoint = "CVMetalTextureGetTexture")]
    public static partial nint CVMetalTextureGetTexture(nint image);

    /// <summary>CVMetalTextureCacheFlush——清空缓存中未使用的纹理映射（内存压力时调用）。</summary>
    /// <param name="textureCache">CVMetalTextureCacheRef。</param>
    /// <param name="options">保留参数（传 0）。</param>
    [LibraryImport("CoreVideo", EntryPoint = "CVMetalTextureCacheFlush")]
    public static partial void CVMetalTextureCacheFlush(nint textureCache, nuint options);

    // 结构类型（AOT 兼容：LayoutKind.Sequential，按 ABI 逐字段映射）

    /// <summary>MTLOrigin——三维原点（3 x NSUInteger = 24 字节，&gt;16 字节按指针传递）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct MTLOrigin
    {
        /// <summary>X 坐标（像素）。</summary>
        public nuint X;
        /// <summary>Y 坐标（像素）。</summary>
        public nuint Y;
        /// <summary>Z 坐标（像素）。</summary>
        public nuint Z;
    }

    /// <summary>MTLSize——三维尺寸（3 x NSUInteger = 24 字节，&gt;16 字节按指针传递）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct MTLSize
    {
        /// <summary>宽（像素）。</summary>
        public nuint Width;
        /// <summary>高（像素）。</summary>
        public nuint Height;
        /// <summary>深（像素）。</summary>
        public nuint Depth;
    }

    // 结构类型（AOT 兼容：LayoutKind.Sequential，按 ABI 逐字段映射）

    /// <summary>MTLRegion——纹理替换区域（origin + size，6 x NSUInteger = 48 字节，&gt;16 字节按指针传递）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct MTLRegion
    {
        /// <summary>区域原点坐标（X / Y / Z，像素）。</summary>
        public nuint X, Y, Z;
        /// <summary>区域尺寸（Width / Height / Depth，像素）。</summary>
        public nuint Width, Height, Depth;
    }

    /// <summary>MTLClearColor——渲染Pass清屏色（4 x double = 32 字节，&gt;16 字节按指针传递）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct MTLClearColor
    {
        /// <summary>清屏色分量（Red / Green / Blue / Alpha，通常 0..1，按附件像素格式解释）。</summary>
        public double Red, Green, Blue, Alpha;
    }

}
