using LingFan.Media.Renderers.D3D11.Shaders;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace LingFan.Media.Renderers.D3D11;

/// <summary>
/// 共享纹理生命周期：按尺寸惰性创建、尺寸变化时整体重建、销毁时释放。
/// </summary>
/// <remarks>
/// <para>纹理、RTV、keyed mutex 与共享句柄是<b>一体</b>的：换尺寸必须四者一起重建，
/// 只换纹理会让 RTV 指向已释放对象、互斥键指向旧纹理。故重建走同一条「先拆后建」路径。</para>
/// <para><c>_version</c> 只在真正重建时递增。消费方以版本号判断缓存导入是否失效，
/// 尺寸未变就不该递增——否则每帧都让消费方白白重新导入一次。</para>
/// <para>legacy 全局共享句柄随纹理销毁自动失效，无需 <c>CloseHandle</c>。</para>
/// </remarks>
internal sealed partial class D3D11SharedSurfaceSource
{
    /// <summary>
    /// 确保共享纹理/RenderTargetView/keyed mutex 就绪，尺寸变化时重建底层纹理
    /// （_version 递增，消费方据此丢弃已缓存导入并重新导入）。
    /// </summary>
    private void EnsureSharedTexture(int w, int h)
    {
        if (_sharedTexture is not null && _texW == w && _texH == h)
            return;

        ReleaseSharedTexture();

        var desc = new Texture2DDescription
        {
            Width = (uint)w,
            Height = (uint)h,
            MipLevels = 1u,
            ArraySize = 1u,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            CPUAccessFlags = CpuAccessFlags.None,
            // 关键：SharedKeyedMutex -> 产生可被跨 D3D11 设备经 IDXGIResource.GetSharedHandle
            // 取出的 legacy 全局共享句柄，并启用 keyed mutex 跨设备同步。
            MiscFlags = ResourceOptionFlags.SharedKeyedMutex,
        };
        _sharedTexture = _device.CreateTexture2D(desc);
        _renderTargetView = _device.CreateRenderTargetView(_sharedTexture, null);

        // 缓存 keyed mutex 裸指针 + 委托（QI 取引用，Dispose 时归还）
        _keyedMutex = _sharedTexture.QueryInterface<IDXGIKeyedMutex>();
        _kmPtr = _keyedMutex.NativePointer;
        _acquire = DxgiKeyedMutexInterop.GetAcquireDelegate(_kmPtr);
        _release = DxgiKeyedMutexInterop.GetReleaseDelegate(_kmPtr);

        // legacy 全局共享句柄（配对 IDXGIResource.GetSharedHandle；Avalonia ImportImage
        // 以 D3D11TextureGlobalSharedHandle 描述符打开）。句柄随纹理销毁自动失效，无需 CloseHandle。
        using var dxgiResource = _sharedTexture.QueryInterface<IDXGIResource>();
        _sharedHandle = dxgiResource.SharedHandle;

        _texW = w;
        _texH = h;
        _version++;
    }

    /// <summary>
    /// 拆除共享纹理及其派生资源，回到「未创建」状态（保留 <c>_version</c>，重建时才递增）。
    /// </summary>
    private void ReleaseSharedTexture()
    {
        // 顺序有讲究：先放 RTV 与 mutex（它们引用纹理），再放纹理。
        _renderTargetView?.Dispose();
        _renderTargetView = null;
        _keyedMutex?.Dispose(); // 归还 QI 引用（纹理随之可释放）
        _keyedMutex = null;
        _kmPtr = IntPtr.Zero;
        _acquire = null;
        _release = null;
        _sharedTexture?.Dispose();
        _sharedTexture = null;
        _sharedHandle = 0;
    }
}
