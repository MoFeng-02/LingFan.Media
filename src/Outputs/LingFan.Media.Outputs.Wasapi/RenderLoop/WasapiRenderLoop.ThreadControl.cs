using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.Versioning;

namespace LingFan.Media.Outputs.Wasapi;

// WasapiRenderLoop 的 线程与 COM 控制（EnsureRenderThread/RunControl/ReleaseComObjects/ReleaseComPtr） 职责段（部分类，由 WasapiRenderLoop.cs 按职责拆分，编译期等价）。
// 线程模型/字段/ctor/属性在主文件。
internal sealed partial class WasapiRenderLoop
{
    internal void EnsureRenderThread()
    {
        lock (_enqueueGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_thread is not null) return;
            var thread = new Thread(RenderThreadProc) { IsBackground = true, Name = "WasapiRenderLoop" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            _thread = thread;
        }
        _started.Wait();
    }

    /// <summary>
    /// 在渲染线程执行控制动作并等待其完成（异常透传）。
    /// </summary>
    internal void RunControl(Action action)
    {
        var item = new RenderItem(ItemKind.Control, null) { Action = action };
        EnqueueItem(item);
        item.Done.Wait();
        if (item.Exception is not null)
            ExceptionDispatchInfo.Throw(item.Exception);
    }

    /// <summary>
    /// 在渲染线程执行带返回值的控制函数并等待其完成（异常透传）。
    /// </summary>
    internal T RunControl<T>(Func<T> func)
    {
        var item = new RenderItem(ItemKind.Control, null) { Func = () => func()! };
        EnqueueItem(item);
        item.Done.Wait();
        if (item.Exception is not null)
            ExceptionDispatchInfo.Throw(item.Exception);
        return (T)(item.Result ?? default(T))!;
    }

    /// <summary>
    /// 释放所有 COM 对象（逆序释放）。由渲染线程在 Shutdown 时调用。
    /// </summary>
    private void ReleaseComObjects()
    {
        if (_audioClientPtr != IntPtr.Zero && _audioClientStop is not null)
        {
            try { _audioClientStop(_audioClientPtr); }
            catch { }
        }
        _deviceRunning = false;

        ReleaseComPtr(ref _audioClockPtr);
        _audioClockGetPosition = null;
        _audioClockGetFrequency = null;
        _audioClockFrequency = 0;

        ReleaseComPtr(ref _simpleVolumePtr);
        _simpleVolumeSetMasterVolume = null;

        ReleaseComPtr(ref _renderClientPtr);
        _renderClientGetBuffer = null;
        _renderClientReleaseBuffer = null;

        ReleaseComPtr(ref _audioClientPtr);
        _audioClientInitialize = null;
        _audioClientGetBufferSize = null;
        _audioClientGetCurrentPadding = null;
        _audioClientIsFormatSupported = null;
        _audioClientGetMixFormat = null;
        _audioClientStart = null;
        _audioClientStop = null;
        _audioClientReset = null;
        _audioClientSetEventHandle = null;
        _audioClientGetService = null;

        ReleaseComPtr(ref _devicePtr);
        _deviceActivate = null;

        ReleaseComPtr(ref _enumeratorPtr);
        _enumeratorGetDefault = null;
    }

    /// <summary>安全释放单个原生 COM 指针（Marshal.Release 减引用计数并置零）。</summary>
    private static void ReleaseComPtr(ref IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return;
        try
        {
            Marshal.Release(ptr);
        }
        catch { }
        ptr = IntPtr.Zero;
    }
}
