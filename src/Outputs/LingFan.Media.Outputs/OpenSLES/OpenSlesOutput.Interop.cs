using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Outputs.OpenSLES;

// OpenSlesOutput 的 vtable 委托声明段（OpenSL ES 函数指针类型 + slCreateEngine 入口）（部分类，由 OpenSlesOutput.cs 按职责拆分，编译期等价）。
internal sealed unsafe partial class OpenSlesOutput
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SLResult_IntPtrDelegate(IntPtr self, IntPtr iid, out IntPtr pInterface);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SLResult_OutObjDelegate(IntPtr self, out IntPtr pObj, uint numInterfaces, IntPtr ids, IntPtr req);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SLResult_SourceSinkDelegate(IntPtr self, out IntPtr pObj, IntPtr pSource, IntPtr pSink, uint numInterfaces, IntPtr ids, IntPtr req);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SLResult_VoidDelegate(IntPtr self); // SLresult (*)(self)，如 BufferQueue.Clear

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SLResult_BoolDelegate(IntPtr self, uint asyncFlag); // SLresult (*Realize)(self, SLboolean=SLuint32)

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Void_SelfDelegate(IntPtr self); // void (*Destroy)(self)

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SLResult_UintDelegate(IntPtr self, uint value);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SLResult_ShortDelegate(IntPtr self, short value); // SLresult (*SetVolumeLevel)(self, SLmillibel/*SLint16*/)

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SLResult_EnqueueDelegate(IntPtr self, IntPtr buffer, uint size);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SLResult_RegisterCallbackDelegate(IntPtr self, BufferQueueCallback callback, IntPtr context);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void BufferQueueCallback(IntPtr bq, IntPtr context);

    // libOpenSLES P/Invoke
    [LibraryImport("libOpenSLES.so")]
    private static partial int slCreateEngine(out IntPtr pEngine, uint numOptions, IntPtr pEngineOptions, uint numInterfaces, IntPtr pInterfaces, IntPtr pInterfaceRequired);

    /// <inheritdoc/>
    public Task InitializeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ThrowIfNotAndroid();
        if (_engineObject != IntPtr.Zero)
            throw new InvalidOperationException("OpenSL ES 输出已初始化，请勿重复调用 InitializeAsync。");
        InitializeCore();
        return Task.CompletedTask; // 契约方法：无真实 I/O await，非伪异步
    }
}
