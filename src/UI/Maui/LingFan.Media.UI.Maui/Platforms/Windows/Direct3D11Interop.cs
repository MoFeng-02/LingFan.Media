using System.Runtime.InteropServices;

namespace LingFan.Media.UI.Maui.Platforms.Windows;

/// <summary>
/// <c>d3d11.dll</c> 上导出、但 Windows SDK 归在 <c>windows.graphics.directx.direct3d11.interop.h</c> 的两个
/// 「WinRT 包装」函数。
/// </summary>
/// <remarks>
/// <para><b>为什么必须调它们</b>：Win2D 的 <c>CanvasDevice.CreateFromDirect3D11Device</c> 与
/// <c>CanvasBitmap.CreateFromDirect3D11Surface</c> 只接受 WinRT 投影类型
/// （<c>Windows.Graphics.DirectX.Direct3D11.IDirect3DDevice</c> / <c>IDirect3DSurface</c>），
/// 而本仓一律以裸 COM 指针（<c>ID3D11Device*</c> / <c>ID3D11Texture2D*</c>）传递原生资源。
/// 这两个导出就是两者之间的唯一官方桥：传入 DXGI 对象，产出 <c>IInspectable*</c>，
/// 再经 CsWinRT 的 <c>MarshalInspectable&lt;T&gt;.FromAbi</c> 转成投影对象。</para>
/// <para><b>函数名易错</b>：表面那个叫 <c>CreateDirect3D11SurfaceFromDXGISurface</c>，
/// 写成 <c>CreateDirect3DSurfaceFromDXGISurface</c> 会在运行时拿到 0 句柄（导出不存在），
/// 且不报错。拼写以 Windows SDK 头文件 <c>direct3d11.interop.h</c> 的导出声明为准。</para>
/// <para>AOT 兼容：源生成 <see cref="LibraryImportAttribute"/>，无运行时封送代码生成。</para>
/// </remarks>
internal static partial class Direct3D11Interop
{
    /// <summary>
    /// 把 DXGI 设备（<c>IDXGIDevice*</c>）包装成 WinRT 的 <c>IDirect3DDevice</c>。
    /// </summary>
    /// <param name="dxgiDevice"><c>IDXGIDevice*</c>（须由 <c>ID3D11Device</c> QueryInterface 得到）。</param>
    /// <param name="graphicsDevice">成功时为 <c>IInspectable*</c>（引用计数已 +1，调用方负责 Release）。</param>
    /// <returns>HRESULT。</returns>
    [LibraryImport("d3d11.dll", EntryPoint = "CreateDirect3D11DeviceFromDXGIDevice", SetLastError = false)]
    internal static partial int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    /// <summary>
    /// 把 DXGI 表面（<c>IDXGISurface*</c>）包装成 WinRT 的 <c>IDirect3DSurface</c>。
    /// </summary>
    /// <param name="dxgiSurface"><c>IDXGISurface*</c>（须由 <c>ID3D11Texture2D</c> QueryInterface 得到）。</param>
    /// <param name="graphicsSurface">成功时为 <c>IInspectable*</c>（引用计数已 +1，调用方负责 Release）。</param>
    /// <returns>HRESULT。</returns>
    [LibraryImport("d3d11.dll", EntryPoint = "CreateDirect3D11SurfaceFromDXGISurface", SetLastError = false)]
    internal static partial int CreateDirect3D11SurfaceFromDXGISurface(IntPtr dxgiSurface, out IntPtr graphicsSurface);
}
