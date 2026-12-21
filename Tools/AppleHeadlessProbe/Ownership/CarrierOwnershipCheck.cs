using LingFan.Media.Abstractions;
using LingFan.Media.Apple.Shared;
using LingFan.Media.GPUShare.Apple;
using LingFan.Media.Renderers.Metal;

namespace AppleHeadlessProbe.Ownership;

/// <summary>
/// Apple 中立帧承载所有权契约自检：构造真实原生对象，在真机验证计数门控 / TryClone / 归零续体。
/// </summary>
/// <remarks>
/// <para>覆盖 <see cref="IOSurfaceResource"/> / <see cref="CVPixelBufferResource"/> / <see cref="MetalTextureResource"/>
/// （管线交付的 MetalIOSurfaceTextureResource 由 --gpu-retain 经探针共享检查器另行覆盖）。</para>
/// <para>每项判据：初始计数 1 → TryClone 成功计数 2 → 释放创建者引用后底层仍存活（计数 1、句柄非零）
/// → 释放克隆后计数归零、句柄归零、归零续体恰触发一次。任一步不满足即 FAIL。</para>
/// </remarks>
internal static class CarrierOwnershipCheck
{
    // MTLPixelFormatBGRA8Unorm（Metal 枚举 ABI 值；渲染层 MetalConstants 为 internal，探针自持同名语义常量）。
    private const nuint MtlPixelFormatBgra8Unorm = 80;

    /// <summary>执行三项承载自检；全部通过返回 true。</summary>
    public static bool Run()
    {
        Console.WriteLine();
        Console.WriteLine("=== Apple 承载所有权契约自检（真实原生对象）===");
        bool ok = true;
        ok &= CheckIOSurface();
        ok &= CheckCVPixelBuffer();
        ok &= CheckMetalTexture();
        Console.WriteLine(ok ? "承载自检判定: PASS" : "承载自检判定: FAIL");
        return ok;
    }

    private static bool CheckIOSurface()
    {
        nint surface = AppleRuntime.CreateBgraIOSurface(64, 64, out _);
        if (surface == nint.Zero) return Fail("IOSurface", "CreateBgraIOSurface 返回 null");
        try
        {
            // 构造借入语义：资源自行 CFRetain，调用方保留自己的 +1。
            var res = new IOSurfaceResource(surface, 64, 64, PixelFormat.BGRA32);
            return Verify("IOSurface", res, () => res.IOSurfaceHandle);
        }
        finally
        {
            AppleRuntime.CFRelease(surface); // 调用方那份引用
        }
    }

    private static bool CheckCVPixelBuffer()
    {
        nint surface = AppleRuntime.CreateBgraIOSurface(64, 64, out _);
        if (surface == nint.Zero) return Fail("CVPixelBuffer", "CreateBgraIOSurface 返回 null");
        try
        {
            int st = AppleRuntime.CVPixelBufferCreateWithIOSurface(nint.Zero, surface, nint.Zero, out nint pb);
            if (st != AppleRuntime.noErr || pb == nint.Zero)
                return Fail("CVPixelBuffer", $"CVPixelBufferCreateWithIOSurface 失败 (status={st})");
            long liveBefore = CVPixelBufferResource.LiveCount;
            var res = new CVPixelBufferResource(pb, 64, 64, PixelFormat.BGRA32); // +1 所有权移交
            bool ok = Verify("CVPixelBuffer", res, () => res.PixelBufferHandle);
            if (CVPixelBufferResource.LiveCount != liveBefore)
                ok &= Fail("CVPixelBuffer", $"存活计数未回到基线（{liveBefore} → {CVPixelBufferResource.LiveCount}）");
            return ok;
        }
        finally
        {
            AppleRuntime.CFRelease(surface);
        }
    }

    private static bool CheckMetalTexture()
    {
        nint device = AppleRuntime.MTLCreateSystemDefaultDevice();
        if (device == nint.Zero) return Fail("MetalTexture", "MTLCreateSystemDefaultDevice 返回 null");
        nint tex;
        nint pool = AppleRuntime.objc_autoreleasePoolPush();
        try
        {
            nint desc = AppleRuntime.objc_msgSendTexture2DDescriptor(AppleRuntime.Class("MTLTextureDescriptor"),
                AppleRuntime.Sel("texture2DDescriptorWithPixelFormat:width:height:mipmapped:"),
                MtlPixelFormatBgra8Unorm, 64, 64, 0);
            tex = AppleRuntime.objc_msgSend(device, AppleRuntime.Sel("newTextureWithDescriptor:"), desc);
        }
        finally
        {
            AppleRuntime.objc_autoreleasePoolPop(pool);
        }
        if (tex == nint.Zero)
        {
            AppleRuntime.objc_release(device);
            return Fail("MetalTexture", "newTextureWithDescriptor 返回 null");
        }
        try
        {
            var res = new MetalTextureResource(64, 64, PixelFormat.BGRA32, tex, ownsHandle: true); // +1 移交
            return Verify("MetalTexture", res, () => res.NativeTextureHandle);
        }
        finally
        {
            AppleRuntime.objc_release(device);
        }
    }

    /// <summary>所有权生命周期通用判据（创建者引用 + 克隆引用两份，归零续体恰一次）。</summary>
    private static bool Verify(string name, IShareableFrameResource res, Func<nint> handle)
    {
        int callbacks = 0;
        res.SetLastReleaseCallback(() => Interlocked.Increment(ref callbacks));
        var frame = new VideoFrame(64, 64, res.Format, res, TimeSpan.Zero, TimeSpan.FromMilliseconds(33), true);
        bool ok = true;
        if (res.RefCount != 1) ok &= Fail(name, $"初始计数 {res.RefCount}（应为 1）");
        if (!frame.TryClone(out VideoFrame? clone) || clone is null)
        {
            frame.Dispose();
            return Fail(name, "TryClone 返回 false（资源不可共享）");
        }
        if (res.RefCount != 2) ok &= Fail(name, $"TryClone 后计数 {res.RefCount}（应为 2）");
        frame.Dispose(); // 释放创建者那份；克隆仍在，底层不得释放
        if (res.RefCount != 1 || handle() == nint.Zero)
            ok &= Fail(name, "克隆持有期间底层被提前释放（计数或句柄失效）");
        clone.Dispose(); // 最后一份 → 归零释放 + 续体
        if (res.RefCount != 0) ok &= Fail(name, $"克隆释放后计数 {res.RefCount}（应为 0）");
        if (handle() != nint.Zero) ok &= Fail(name, "归零后句柄未清零");
        if (callbacks != 1) ok &= Fail(name, $"归零续体触发 {callbacks} 次（应恰 1 次）");
        if (ok) Console.WriteLine($"  PASS  {name}：TryClone/计数门控/归零续体全部成立");
        return ok;
    }

    private static bool Fail(string name, string reason)
    {
        Console.WriteLine($"  FAIL  {name}：{reason}");
        return false;
    }
}
