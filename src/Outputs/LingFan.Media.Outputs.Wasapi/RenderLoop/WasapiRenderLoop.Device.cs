using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.Versioning;

namespace LingFan.Media.Outputs.Wasapi;

// WasapiRenderLoop 的 设备获取（InitializeCore：COM 单元初始化 + 默认渲染设备枚举） 职责段（部分类，由 WasapiRenderLoop.cs 按职责拆分，编译期等价）。
// 本段方法均经 RunControl 封送或仅在唯一 STA 渲染线程执行。
internal sealed partial class WasapiRenderLoop
{
    /// <summary>
    /// 初始化 COM 单元并获取默认音频渲染设备（在渲染线程内执行）。
    /// </summary>
    private void InitializeCore()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_devicePtr != IntPtr.Zero)
            throw new InvalidOperationException("InitializeAsync 已调用，请勿重复调用。");

        // 注意：COM 单元（STA）的 CoInitializeEx 已在渲染线程（RenderThreadProc）内完成。
        // 本方法在渲染线程上执行，故此处不再初始化/反初始化 COM 单元。

        try
        {
            // 2. 创建 IMMDeviceEnumerator
            var clsid = WasapiInterop.CLSID_MMDeviceEnumerator;
            var iid = WasapiInterop.IID_IMMDeviceEnumerator;
            int hr = WasapiInterop.CoCreateInstance(
                ref clsid, IntPtr.Zero, WasapiInterop.CLSCTX_ALL,
                ref iid, out IntPtr pEnumerator);
            Marshal.ThrowExceptionForHR(hr);

            _enumeratorPtr = pEnumerator;   // 持有 CoCreateInstance 返回的引用（refcount 由本类拥有）
            _enumeratorGetDefault = ComVTable.Get<IMMDeviceEnumerator_GetDefaultAudioEndpoint>(pEnumerator, 1);
            LogOpen("CoCreateInstance(Enumerator)");

            // 3. 获取默认音频渲染设备
            hr = _enumeratorGetDefault(
                _enumeratorPtr,
                WasapiInterop.EDataFlow_Render,
                WasapiInterop.ERole_Console,
                out IntPtr pDevice);
            Marshal.ThrowExceptionForHR(hr);

            _devicePtr = pDevice;   // 持有 GetDefaultAudioEndpoint 返回的引用
            _deviceActivate = ComVTable.Get<IMMDevice_Activate>(pDevice, 0);
            LogOpen("GetDefaultAudioEndpoint");
        }
        catch
        {
            // 初始化失败，清理已创建的 COM 对象（CoUninitialize 由渲染线程 proc 的 finally 负责）
            ReleaseComObjects();
            throw;
        }

        _logger.LogDebug("WASAPI 设备枚举器已创建，默认渲染设备已获取。");
    }
}
