using System.Runtime.InteropServices;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace LingFan.Media.GPUShare.D3D11.Readback;

/// <summary>
/// D3D11 纹理设备侧拷贝（GPU blit）——把指定子资源拷入一张独立拥有的新纹理。
/// </summary>
/// <remarks>
/// <para>消费方：硬解帧资源的 <c>TryCopy</c>（GPU 拷贝优先路径）。产物为单切片、
/// 可采样（ShaderResource）的独立纹理，脱离解码器纹理数组与共享互斥，调用方取得 COM 引用所有权。</para>
/// <para>引用计数：返回的指针已 AddRef，调用方负责 Release；失败返回 <see cref="IntPtr.Zero"/>。
/// 内部 Vortice 包装与源指针共享同一 COM 引用、不 Dispose 源（避免重复 Release）。</para>
/// <para>KeyedMutex 纹理自动 AcquireSync/ReleaseSync；拷贝后 Flush 确保独立使用前已完成。</para>
/// <para>异步策略：同步（sync/native 分类）——GPU 拷贝为同步原生调用，无 I/O await。</para>
/// </remarks>
public static class D3D11TextureCopy
{
    /// <summary>
    /// 把源纹理子资源设备侧拷贝为一张独立新纹理。
    /// </summary>
    /// <param name="texturePtr">ID3D11Texture2D COM 指针（调用方持有引用，本方法不改变其计数）。</param>
    /// <param name="subresource">源纹理数组子资源索引。</param>
    /// <returns>新纹理 COM 指针（已 AddRef，调用方 Release）；失败返回 <see cref="IntPtr.Zero"/>。</returns>
    public static IntPtr Copy(IntPtr texturePtr, int subresource)
    {
        if (texturePtr == IntPtr.Zero) return IntPtr.Zero;
        try
        {
            var src = new ID3D11Texture2D(texturePtr); // 共享源指针，不 Dispose
            // 共享设备的包装按原生指针在运行时内复用，工厂持有同一实例。
            // 直接 using 会在退出时释放工厂的包装，令共享上下文指针归零、并发调用抛空引用，
            // 因此本次调用持有自己的 COM 引用并只释放这一份。
            var sharedDevice = src.Device;
            IntPtr devicePtr = sharedDevice.NativePointer;
            Marshal.AddRef(devicePtr);
            using var device = new ID3D11Device(devicePtr);
            var sharedContext = device.ImmediateContext;
            IntPtr contextPtr = sharedContext.NativePointer;
            Marshal.AddRef(contextPtr);
            using var context = new ID3D11DeviceContext(contextPtr);

            IDXGIKeyedMutex? keyedMutex = null;
            try { keyedMutex = src.QueryInterface<IDXGIKeyedMutex>(); }
            catch (Exception) { keyedMutex = null; }
            bool acquired = false;
            if (keyedMutex != null)
            {
                try { keyedMutex.AcquireSync(0, unchecked((int)0xFFFFFFFF)); acquired = true; }
                catch (Exception) { acquired = false; }
            }

            try
            {
                var desc = src.Description;
                var dstDesc = new Texture2DDescription
                {
                    Width = desc.Width,
                    Height = desc.Height,
                    MipLevels = 1u,
                    ArraySize = 1u,
                    Format = desc.Format,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.ShaderResource,
                    CPUAccessFlags = CpuAccessFlags.None,
                    MiscFlags = ResourceOptionFlags.None,
                };

                using var dst = device.CreateTexture2D(dstDesc);
                context.CopySubresourceRegion(dst, 0u, 0u, 0u, 0u, src, (uint)subresource, null);
                context.Flush();

                IntPtr dstPtr = dst.NativePointer;
                Marshal.AddRef(dstPtr); // 移交一份引用给调用方（dst 的 using 释放其自身引用）
                return dstPtr;
            }
            finally
            {
                if (acquired && keyedMutex != null) keyedMutex.ReleaseSync(0);
                keyedMutex?.Dispose();
            }
        }
        catch (Exception)
        {
            return IntPtr.Zero;
        }
    }
}