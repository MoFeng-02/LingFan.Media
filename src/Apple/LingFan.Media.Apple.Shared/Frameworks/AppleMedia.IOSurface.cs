using System.Runtime.InteropServices;

namespace LingFan.Media.Apple.Shared;

/// <summary>
/// AppleRuntime 的 IOSurface 与 CoreFoundation 容器绑定分部。
/// </summary>
/// <remarks>
/// <para>用于创建可供 Metal 纹理导入与跨队列共享的 BGRA8 IOSurface；调用方取得 +1 引用，
/// 须在不再需要时调用 <see cref="CFRelease"/>。</para>
/// <para>所有调用仅在 macOS / iOS 运行时发生；跨平台编译不触发原生符号解析。</para>
/// </remarks>
public static unsafe partial class AppleRuntime
{
    private const int CFNumberSInt32Type = 3;
    private const int IOSurfaceRowAlignment = 64;
    private const uint IOSurfacePixelFormatBgra = 0x42475241; // 'BGRA'

    /// <summary>CoreFoundation：<c>CFDictionaryCreateMutable</c>——创建可变字典。</summary>
    /// <param name="allocator">CFAllocator（Zero = 默认）。</param>
    /// <param name="capacity">初始容量提示。</param>
    /// <param name="keyCallBacks">键回调表指针（可空）。</param>
    /// <param name="valueCallBacks">值回调表指针（可空）。</param>
    /// <returns>CFMutableDictionaryRef（+1，调用方 CFRelease）；失败返回 Zero。</returns>
    [LibraryImport("CoreFoundation", EntryPoint = "CFDictionaryCreateMutable")]
    public static partial nint CFDictionaryCreateMutable(
        nint allocator, nint capacity, nint keyCallBacks, nint valueCallBacks);

    /// <summary>CoreFoundation：<c>CFDictionarySetValue</c>——写入一个键值。</summary>
    /// <param name="dict">CFMutableDictionaryRef。</param>
    /// <param name="key">键（CFStringRef）。</param>
    /// <param name="value">值（CFTypeRef）。</param>
    [LibraryImport("CoreFoundation", EntryPoint = "CFDictionarySetValue")]
    public static partial void CFDictionarySetValue(nint dict, nint key, nint value);

    /// <summary>CoreFoundation：<c>CFNumberCreate</c>——创建 CFNumber。</summary>
    /// <param name="allocator">CFAllocator（Zero = 默认）。</param>
    /// <param name="numberType">CFNumberType（3 = kCFNumberSInt32Type）。</param>
    /// <param name="valuePtr">数值地址。</param>
    /// <returns>CFNumberRef（+1，调用方 CFRelease）。</returns>
    [LibraryImport("CoreFoundation", EntryPoint = "CFNumberCreate")]
    public static partial nint CFNumberCreate(nint allocator, int numberType, int* valuePtr);

    /// <summary>IOSurface：<c>IOSurfaceCreate</c>——按属性字典创建 IOSurface。</summary>
    /// <param name="properties">属性字典（CFDictionaryRef）。</param>
    /// <returns>IOSurfaceRef（+1，调用方 CFRelease）；失败返回 Zero。</returns>
    [LibraryImport("IOSurface", EntryPoint = "IOSurfaceCreate")]
    public static partial nint IOSurfaceCreate(nint properties);

    /// <summary>
    /// 创建 BGRA8（<c>kCVPixelFormatType_32BGRA</c> 等价）IOSurface，供 Metal 渲染目标与外部导入共用。
    /// </summary>
    /// <param name="width">像素宽度（正数）。</param>
    /// <param name="height">像素高度（正数）。</param>
    /// <param name="bytesPerRow">输出的行步长（按 64 字节对齐）。</param>
    /// <returns>IOSurfaceRef（+1，调用方负责 CFRelease）。</returns>
    /// <exception cref="ArgumentOutOfRangeException">宽高非正或尺寸溢出。</exception>
    /// <exception cref="InvalidOperationException">CoreFoundation 字典或 IOSurface 创建失败。</exception>
    public static nint CreateBgraIOSurface(int width, int height, out int bytesPerRow)
    {
        if (width <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "IOSurface 宽度必须为正数。");
        if (height <= 0)
            throw new ArgumentOutOfRangeException(nameof(height), "IOSurface 高度必须为正数。");

        long rowBytes = ((long)width * 4 + IOSurfaceRowAlignment - 1) & ~(long)(IOSurfaceRowAlignment - 1);
        long totalBytes = rowBytes * height;
        if (rowBytes > int.MaxValue || totalBytes > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(width), "IOSurface 尺寸超出 32 位属性范围。");
        bytesPerRow = (int)rowBytes;

        nint keyCallbacks = GetGlobalSymbol("CoreFoundation", "kCFTypeDictionaryKeyCallBacks");
        nint valueCallbacks = GetGlobalSymbol("CoreFoundation", "kCFTypeDictionaryValueCallBacks");
        if (keyCallbacks == nint.Zero || valueCallbacks == nint.Zero)
            throw new InvalidOperationException("CoreFoundation 类型回调表不可用。");

        nint pool = objc_autoreleasePoolPush();
        nint dict = nint.Zero;
        try
        {
            dict = CFDictionaryCreateMutable(nint.Zero, 4, keyCallbacks, valueCallbacks);
            if (dict == nint.Zero)
                throw new InvalidOperationException("CFDictionaryCreateMutable 返回 null。");

            SetInt32(dict, "IOSurfaceWidth", width);
            SetInt32(dict, "IOSurfaceHeight", height);
            SetInt32(dict, "IOSurfaceBytesPerRow", bytesPerRow);
            SetInt32(dict, "IOSurfacePixelFormat", unchecked((int)IOSurfacePixelFormatBgra));

            nint surface = IOSurfaceCreate(dict);
            if (surface == nint.Zero)
                throw new InvalidOperationException(
                    $"IOSurfaceCreate 返回 null（width={width}, height={height}, bytesPerRow={bytesPerRow}）。");
            return surface;
        }
        finally
        {
            if (dict != nint.Zero)
                CFRelease(dict);
            objc_autoreleasePoolPop(pool);
        }
    }

    private static void SetInt32(nint dict, string key, int value)
    {
        nint keyString = MakeNSString(key);
        if (keyString == nint.Zero)
            throw new InvalidOperationException($"无法创建 IOSurface 属性键 {key}。");
        nint number = CFNumberCreate(nint.Zero, CFNumberSInt32Type, &value);
        if (number == nint.Zero)
            throw new InvalidOperationException($"无法创建 IOSurface 属性值 {key}={value}。");
        try
        {
            CFDictionarySetValue(dict, keyString, number);
        }
        finally
        {
            CFRelease(number);
        }
    }
}
