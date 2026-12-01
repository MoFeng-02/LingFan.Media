using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LingFan.Media.Interop;
namespace LingFan.Media.GPUShare.D3D11;

// D3D11Interop 的 vtable 校准烟测职责段（部分类，按职责拆分，编译期等价）。
// 槽位模块归属校验（VirtualQuery AllocationBase）与良性烟测（捕捉同 DLL 错函数）；
// COM 基础原语在 Core 主段。
public static unsafe partial class D3D11Interop
{
    /// <summary>
    /// 校准 device/context 的关键 vtable 槽位：DLL 归属（VirtualQuery）+ 良性调用烟测。
    /// 任一失败抛 <see cref="InvalidOperationException"/>（loud、可诊断）。
    /// </summary>
    /// <param name="devicePtr">有效 D3D11 设备指针（共享或本次创建均可）。</param>
    /// <param name="contextPtr">有效 D3D11 设备上下文指针。</param>
    public static void VerifyVtableLayout(IntPtr devicePtr, IntPtr contextPtr)
    {
        if (devicePtr == IntPtr.Zero || contextPtr == IntPtr.Zero)
            throw new ArgumentException("校准需要有效的 device/context 指针", nameof(devicePtr));

        IntPtr d3d11Base = GetModuleHandle("d3d11.dll");
        IntPtr dxgiBase = GetModuleHandle("dxgi.dll");
        if (d3d11Base == IntPtr.Zero || dxgiBase == IntPtr.Zero)
            throw new InvalidOperationException("d3d11.dll / dxgi.dll 未加载，无法校准 vtable");

        CheckSlotModule(devicePtr, 5, d3d11Base, "ID3D11Device.CreateTexture2D");
        CheckSlotModule(contextPtr, 111, d3d11Base, "ID3D11DeviceContext.Flush");
        CheckSlotModule(contextPtr, 46, d3d11Base, "ID3D11DeviceContext.CopySubresourceRegion");

        IntPtr videoDevicePtr = QueryInterface(devicePtr, IID_ID3D11VideoDevice);
        try
        {
            CheckSlotModule(videoDevicePtr, 4, d3d11Base, "ID3D11VideoDevice.CreateVideoProcessor");
            CheckSlotModule(videoDevicePtr, 10, d3d11Base, "ID3D11VideoDevice.CreateVideoProcessorEnumerator");
            CheckSlotModule(videoDevicePtr, 8, d3d11Base, "ID3D11VideoDevice.CreateVideoProcessorInputView");
            CheckSlotModule(videoDevicePtr, 9, d3d11Base, "ID3D11VideoDevice.CreateVideoProcessorOutputView");

            IntPtr videoContextPtr = QueryInterface(contextPtr, IID_ID3D11VideoContext);
            try
            {
                CheckSlotModule(videoContextPtr, 53, d3d11Base, "ID3D11VideoContext.VideoProcessorBlt");
            }
            finally
            {
                Release(videoContextPtr);
            }
        }
        finally
        {
            Release(videoDevicePtr);
        }

        // 良性烟测：捕捉「同 DLL、错函数」类槽位错误。
        SmokeTestCreateTexture2D(devicePtr);
        SmokeTestFlush(contextPtr);
        SmokeTestCopySubresourceRegion(devicePtr, contextPtr);
    }

    private static void CheckSlotModule(IntPtr comPtr, int slot, IntPtr expectedBase, string label)
    {
        IntPtr fp = ComVTable.ReadSlot(comPtr, slot);
        if (fp == IntPtr.Zero)
            throw new InvalidOperationException($"vtable 槽位 {slot} ({label}) 解析为空指针：槽位错");

        if (VirtualQuery(fp, out MemoryBasicInformation mbi, new IntPtr(Unsafe.SizeOf<MemoryBasicInformation>())) == IntPtr.Zero)
            throw new InvalidOperationException($"VirtualQuery 失败（{label}），无法校准槽位 {slot}");

        if (mbi.AllocationBase != expectedBase)
            throw new InvalidOperationException(
                $"vtable 槽位 {slot} ({label}) 解析越界：函数属于模块 {mbi.AllocationBase} 而非预期 {expectedBase}（槽位错/野指针）");
    }

    private static void SmokeTestCreateTexture2D(IntPtr devicePtr)
    {
        var desc = new D3D11Texture2DDesc
        {
            Width = 1,
            Height = 1,
            MipLevels = 1,
            ArraySize = 1,
            Format = FormatB8G8R8A8Unorm,
            SampleDesc = new DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = 0,
            BindFlags = BindRenderTarget,
            CPUAccessFlags = 0,
            MiscFlags = 0,
        };

        IntPtr tex;
        try
        {
            tex = CreateTexture2D(devicePtr, desc);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("vtable 槽位 5 (CreateTexture2D) 烟测失败：槽位错或野指针", ex);
        }

        if (tex == IntPtr.Zero)
            throw new InvalidOperationException("vtable 槽位 5 (CreateTexture2D) 返回 null：槽位错");

        Release(tex);
    }

    private static void SmokeTestFlush(IntPtr contextPtr)
    {
        try
        {
            Flush(contextPtr);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("vtable 槽位 111 (Flush) 烟测失败：槽位错或野指针", ex);
        }
    }

    private static void SmokeTestCopySubresourceRegion(IntPtr devicePtr, IntPtr contextPtr)
    {
        // 1x1 单平面纹理：把 src 拷到 dst，验证槽位 46 解析正确（错槽位会调用无关方法 -> AV/异常）。
        // 目的仅校验 vtable 槽位，不关心像素内容。
        var desc = new D3D11Texture2DDesc
        {
            Width = 1,
            Height = 1,
            MipLevels = 1,
            ArraySize = 1,
            Format = FormatB8G8R8A8Unorm,
            SampleDesc = new DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = 0,
            BindFlags = 0,
            CPUAccessFlags = 0,
            MiscFlags = 0,
        };

        IntPtr src = IntPtr.Zero;
        IntPtr dst = IntPtr.Zero;
        try
        {
            src = CreateTexture2D(devicePtr, desc);
            dst = CreateTexture2D(devicePtr, desc);
            try
            {
                CopySubresourceRegion(contextPtr, dst, 0, 0, 0, 0, src, 0, IntPtr.Zero);
                Flush(contextPtr);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("vtable 槽位 46 (CopySubresourceRegion) 烟测失败：槽位错或野指针", ex);
            }
        }
        finally
        {
            if (dst != IntPtr.Zero)
                Release(dst);
            if (src != IntPtr.Zero)
                Release(src);
        }
    }
}
