using System.Runtime.InteropServices;
using LingFan.Media.Abstractions;
using Vortice.Direct3D11;

namespace LingFan.Media.GPUShare.D3D11;

/// <summary>
/// D3D11 帧资源中立出口导出器：把硬解 NV12 切片导出为携带 DXGI 共享 NT 句柄的 <see cref="FrameExportDescriptor"/>。
/// </summary>
/// <remarks>
/// <para>出口=导入对称：描述符 Kind=<see cref="SharedGpuHandleKind.D3D11TextureNtHandle"/>，下游一次映射为
/// <see cref="GpuFrameImportKind.D3D11SharedHandle"/> 导入源（Handle/Width/Height/Format 对应）喂给自有管线。</para>
/// <para>寿命钉扎：AccessMode=SharedReference，LifetimeOwner 持有导出纹理 COM 引用（共享句柄有效期随纹理存活），
/// 下游用完 Dispose 它即释放纹理。失败路径不产生句柄（导出器内部已释放），不虚报成功。</para>
/// <para>同步：KeyedMutex 模型，取锁/交还键 0（与导出器 AcquireSync(0)/ReleaseSync(0) 一致）。</para>
/// <para>异步策略：同步（sync/native 分类）。</para>
/// </remarks>
public static class D3D11FrameExporter
{
    /// <summary>尝试导出中立出口描述符。</summary>
    /// <param name="texturePtr">源 ID3D11Texture2D COM 指针（调用方持有引用，本方法不改变其计数）。</param>
    /// <param name="subresource">源纹理数组切片索引。</param>
    /// <param name="width">帧宽。</param>
    /// <param name="height">帧高。</param>
    /// <param name="format">源像素格式（保留源格式）。</param>
    /// <param name="descriptor">成功时为出口描述符；失败为 default。</param>
    /// <returns>导出是否成功。</returns>
    public static bool TryExport(IntPtr texturePtr, int subresource, int width, int height,
        PixelFormat format, out FrameExportDescriptor descriptor)
    {
        descriptor = default;
        if (texturePtr == IntPtr.Zero || width <= 0 || height <= 0) return false;
        try
        {
            var src = new ID3D11Texture2D(texturePtr); // 共享源指针，不 Dispose
            using var device = src.Device;
            using var context = device.ImmediateContext;
            using var exporter = new D3D11Nv12SharedHandleExporter(device.NativePointer, context.NativePointer);
            if (!exporter.TryExportNv12(texturePtr, subresource, width, height,
                    out IntPtr sharedHandle, out IntPtr exportedTexture, out _) || sharedHandle == IntPtr.Zero)
            {
                if (exportedTexture != IntPtr.Zero) Marshal.Release(exportedTexture);
                return false;
            }

            var owner = new ReleaseOwner(exportedTexture);
            descriptor = new FrameExportDescriptor(
                Handle: sharedHandle,
                Kind: SharedGpuHandleKind.D3D11TextureNtHandle,
                Width: width,
                Height: height,
                Version: 0,
                Format: format,
                ColorInfo: null,
                RotationDegrees: 0,
                AccessMode: FrameAccessMode.SharedReference,
                LifetimeOwner: owner,
                SyncMode: SharedGpuSyncMode.KeyedMutex,
                Semaphores: null,
                ConsumerAcquireKey: 0,
                ConsumerReleaseKey: 0)
            {
                SubresourceIndex = 0,
                ArrayLayers = 1
            };
            return true;
        }
        catch (Exception)
        {
            descriptor = default;
            return false;
        }
    }

    /// <summary>寿命钉扎所有者：Dispose 时释放导出纹理 COM 引用（幂等）。</summary>
    private sealed class ReleaseOwner : IDisposable
    {
        private IntPtr _ptr;
        public ReleaseOwner(IntPtr ptr) => _ptr = ptr;
        public void Dispose()
        {
            var p = Interlocked.Exchange(ref _ptr, IntPtr.Zero);
            if (p != IntPtr.Zero) Marshal.Release(p);
        }
    }
}