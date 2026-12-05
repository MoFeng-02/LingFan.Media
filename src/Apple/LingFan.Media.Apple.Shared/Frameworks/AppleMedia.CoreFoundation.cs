using System.Runtime.InteropServices;

namespace LingFan.Media.Apple.Shared;

/// <summary>
/// AppleRuntime 的 CoreFoundation（CF 分配器/容器） 绑定分部。全量绑定约定（库名重定向/ABI/所有权）见 AppleMedia.cs 类头。
/// </summary>
public static unsafe partial class AppleRuntime
{
    /// <summary>CoreFoundation：<c>CFAllocatorGetDefault</c>——取得默认分配器（借入引用，不释放）。</summary>
    [LibraryImport("CoreFoundation", EntryPoint = "CFAllocatorGetDefault")]
    public static partial nint CFAllocatorGetDefault();

    private static nint? _kCFAllocatorNull;
    /// <summary>解析 <c>kCFAllocatorNull</c> 全局常量（CFAllocatorRef，表示"不拥有/不释放内存"）。惰性缓存。</summary>
    public static nint kCFAllocatorNull
    {
        get
        {
            if (_kCFAllocatorNull.HasValue) return _kCFAllocatorNull.Value;
            nint sym = GetGlobalSymbol("CoreFoundation", "kCFAllocatorNull");
            _kCFAllocatorNull = sym == nint.Zero ? nint.Zero : Marshal.ReadIntPtr(sym);
            return _kCFAllocatorNull.Value;
        }
    }

    /// <summary>CoreFoundation：<c>CFDictionaryGetValue</c>——按键取值（借入引用；键不存在返回 0）。</summary>
    [LibraryImport("CoreFoundation", EntryPoint = "CFDictionaryGetValue")]
    public static partial nint CFDictionaryGetValue(nint dict, nint key);

    /// <summary>CoreFoundation：<c>CFDictionaryContainsKey</c>——字典是否含键（非 0 = 含）。</summary>
    [LibraryImport("CoreFoundation", EntryPoint = "CFDictionaryContainsKey")]
    public static partial byte CFDictionaryContainsKey(nint dict, nint key);

    /// <summary>CoreFoundation：<c>CFDataGetLength</c>——CFData 字节长度。</summary>
    [LibraryImport("CoreFoundation", EntryPoint = "CFDataGetLength")]
    public static partial nint CFDataGetLength(nint data);

    /// <summary>CoreFoundation：<c>CFDataGetBytePtr</c>——CFData 只读字节指针（生命周期随 CFData）。</summary>
    [LibraryImport("CoreFoundation", EntryPoint = "CFDataGetBytePtr")]
    public static partial nint CFDataGetBytePtr(nint data);

    /// <summary>CoreFoundation：<c>CFBooleanGetValue</c>——CFBoolean 布尔值（非 0 = true）。</summary>
    [LibraryImport("CoreFoundation", EntryPoint = "CFBooleanGetValue")]
    public static partial byte CFBooleanGetValue(nint boolean);

    /// <summary>CoreFoundation：<c>CFArrayGetCount</c>——CFArray 元素个数。</summary>
    [LibraryImport("CoreFoundation", EntryPoint = "CFArrayGetCount")]
    public static partial nint CFArrayGetCount(nint array);

    /// <summary>CoreFoundation：<c>CFArrayGetValueAtIndex</c>——按下标取元素（借入引用；越界为未定义行为）。</summary>
    [LibraryImport("CoreFoundation", EntryPoint = "CFArrayGetValueAtIndex")]
    public static partial nint CFArrayGetValueAtIndex(nint array, nint index);
}
