using System;
using System.Runtime.InteropServices;

namespace LingFan.Media.Apple.Shared;

/// <summary>
/// Objective-C 对象的所有权 SafeHandle：构造时持有既有的 +1 对象（不额外 retain），
/// <see cref="ReleaseHandle"/> 调用一次 <see cref="AppleRuntime.objc_release"/> 平衡引用计数。
/// </summary>
/// <remarks>
/// <para>用于把 Cocoa 所有权模型接入确定性释放，防止引用计数泄漏。
/// 仅适用于按 Cocoa 规则返回 +1 的对象（alloc / new* / MTLCreateSystemDefaultDevice 等）；
/// autoreleased 对象（getter / 工厂方法）不应包入本句柄，应由 autorelease 池回收。</para>
/// </remarks>
public sealed class SafeAppleObject : SafeHandle
{
    /// <summary>以既有的 +1 原生对象构造（不再额外 retain）。</summary>
    /// <param name="ptr">已 +1 的原生对象指针。</param>
    /// <param name="ownsHandle">是否拥有并负责释放（默认 true）。</param>
    public SafeAppleObject(nint ptr, bool ownsHandle = true) : base(nint.Zero, ownsHandle)
    {
        SetHandle(ptr);
    }

    /// <inheritdoc />
    public override bool IsInvalid => handle == nint.Zero;

    /// <inheritdoc />
    protected override bool ReleaseHandle()
    {
        if (handle != nint.Zero)
            AppleRuntime.objc_release(handle);
        return true;
    }
}

/// <summary>
/// CoreFoundation 类型（IOSurfaceRef / CVPixelBufferRef 等）的所有权 SafeHandle：
/// 构造时持有既有的 +1 引用（不额外 retain），<see cref="ReleaseHandle"/> 调用一次
/// <see cref="AppleRuntime.CFRelease"/> 平衡引用计数。
/// </summary>
public sealed class SafeCFTypeRef : SafeHandle
{
    /// <summary>以既有的 +1 CF 对象构造（不再额外 retain）。</summary>
    /// <param name="ptr">已 +1 的 CF 对象指针。</param>
    /// <param name="ownsHandle">是否拥有并负责释放（默认 true）。</param>
    public SafeCFTypeRef(nint ptr, bool ownsHandle = true) : base(nint.Zero, ownsHandle)
    {
        SetHandle(ptr);
    }

    /// <inheritdoc />
    public override bool IsInvalid => handle == nint.Zero;

    /// <inheritdoc />
    protected override bool ReleaseHandle()
    {
        if (handle != nint.Zero)
            AppleRuntime.CFRelease(handle);
        return true;
    }
}

