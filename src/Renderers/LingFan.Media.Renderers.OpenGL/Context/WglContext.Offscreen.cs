using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Renderers.OpenGL.Context;

// WglContext 的离屏窗口职责段（部分类）：工厂级离屏 GL 上下文的隐藏消息窗口。
// 窗口创建/销毁固定在专用常驻 STA 线程（线程池原生线程身份会漂移，
// DestroyWindow 跨线程静默失败）；HWND_MESSAGE 纯消息窗口杜绝系统机制意外销毁。
internal sealed unsafe partial class WglContext
{
        // 类过程委托须保活，否则被 GC 后 lpfnWndProc 悬空 ⇒ 野调用崩溃（同 OpenGLHeadfulPlaybackProbe）。
    private static WndProcDelegate? _offscreenWndProcKeepAlive;

    // 专用常驻 STA 线程：离屏窗口的创建/销毁都必须在同一原生线程上执行——
    // DestroyWindow 跨线程调用会静默失败（窗口泄漏），而线程池线程原生身份会随任务漂移，
    // 导致「创建线程」早已不存在、窗口永远无法被正确销毁。常驻线程原生身份稳定，杜绝该问题。
    private static readonly object _windowThreadGate = new();
    private static Thread? _windowThread;
    private static System.Collections.Concurrent.BlockingCollection<(Func<nint> Work, TaskCompletionSource<nint> Tcs)>? _windowWorkQueue;

    /// <summary>在专用窗口线程上执行窗口创建（返回 HWND）。</summary>
    private static nint RunOnWindowThread(Func<nint> work)
    {
        lock (_windowThreadGate)
        {
            if (_windowThread is null)
            {
                _windowWorkQueue = new System.Collections.Concurrent.BlockingCollection<(Func<nint>, TaskCompletionSource<nint>)>();
                var queue = _windowWorkQueue;
                _windowThread = new Thread(() =>
                {
                    foreach (var (w, tcs) in queue.GetConsumingEnumerable())
                    {
                        try { tcs.SetResult(w()); }
                        catch (Exception ex) { tcs.SetException(ex); }
                    }
                }) { IsBackground = true, Name = "LingFanGLWindow" };
                // STA 仅 Windows 需要（WGL 消息窗口）；本方法只在 Windows 路径被调用。
                if (OperatingSystem.IsWindows())
                    _windowThread.SetApartmentState(ApartmentState.STA);
                _windowThread.Start();
            }
        }
        var tcs = new TaskCompletionSource<nint>(TaskCreationOptions.RunContinuationsAsynchronously);
        _windowWorkQueue!.Add((work, tcs));
        return tcs.Task.GetAwaiter().GetResult();
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint WndProcDelegate(nint hWnd, uint msg, nint wParam, nint lParam);

    private const string OffscreenClassName = "LingFanGLDeviceCtx";

    // HWND_MESSAGE(-3)：纯消息窗口——不参与广播消息/DWM/系统窗口管理，杜绝隐藏顶层窗口
    // 被系统机制（挂起检测/幽灵化/会话广播）意外销毁导致 DC 失效（wglMakeCurrent err=0 根因）。
    private static readonly nint HwndMessage = new(-3);

    /// <summary>
    /// 创建工厂级离屏 GL 上下文（隐藏 1×1 窗口 + WGL 3.3 core），作为共享组所有者。
    /// 供 <see cref="OpenGLOffscreenDeviceContext"/> 在解码器初始化前建立，使解码侧产出的 GL 纹理
    /// 经共享组对渲染器 on-screen 上下文可见（零拷贝路径的共享组基础）。
    /// </summary>
    public static WglContext CreateOffscreen(ILogger? logger = null)
    {
        nint hwnd = CreateHiddenWindow();
        try
        {
            return new WglContext(hwnd, logger, shareContext: default, ownsWindow: true);
        }
        catch
        {
            // 构造失败时窗口尚未移交所有权，由此处销毁，避免隐藏窗口泄漏（回到创建线程执行）。
            nint orphan = hwnd;
            RunOnWindowThread(() => { GLNative.DestroyWindow(orphan); return nint.Zero; });
            throw;
        }
    }

    private static nint CreateHiddenWindow()
    {
        // 窗口创建/销毁固定在专用常驻 STA 线程（线程池原生线程身份会漂移，DestroyWindow 跨线程静默失败）。
        return RunOnWindowThread(CreateHiddenWindowCore);
    }

    private static nint CreateHiddenWindowCore()
    {
        _offscreenWndProcKeepAlive = StaticWndProc; // 保活，防止类过程被 GC
        nint namePtr = nint.Zero;
        try
        {
            namePtr = Marshal.StringToHGlobalUni(OffscreenClassName);
            // CS_OWNDC(0x0020)：WGL 上下文要求绑定窗口私有 DC——默认类样式的共享 DC 会被系统
            // 按 LRU 回收复用，导致 wglMakeCurrent 对自己刚用过的 DC 间歇性失败(err=0)。
            const uint CsOwndc = 0x0020;
            // 诊断（LINGFAN_WGL_DIAG=1）：记录窗口创建/销毁现场（线程+托管栈），定位「谁销毁了离屏窗口」。
            bool diag = Environment.GetEnvironmentVariable("LINGFAN_WGL_DIAG") == "1";
            if (diag)
                Console.Error.WriteLine($"[WGL-DIAG] CreateHiddenWindow：线程={Environment.CurrentManagedThreadId}\n{Environment.StackTrace}");
            var wc = new GLNative.WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<GLNative.WNDCLASSEXW>(),
                style = CsOwndc,
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_offscreenWndProcKeepAlive),
                hbrBackground = GLNative.GetStockObject(4), // BLACK_BRUSH
                lpszClassName = namePtr,
                lpszMenuName = nint.Zero,
            };
            ushort atom = GLNative.RegisterClassExW(ref wc);
            if (atom == 0)
            {
                // 窗口类 LingFanGLDeviceCtx 为进程级全局名。本进程另一离屏 GL 上下文（共享组所有者）已注册过同名类时，
                // RegisterClassExW 返回 0 且 GetLastError=ERROR_CLASS_ALREADY_EXISTS(1410)，属可复用既有类的良性情形，非失败。
                // 若不特判，多实例（如探针同时持有装饰器工厂与 DI 单例工厂）会在此误抛，阻断零拷贝导入。
                const int ERROR_CLASS_ALREADY_EXISTS = 1410;
                if (Marshal.GetLastPInvokeError() != ERROR_CLASS_ALREADY_EXISTS)
                    throw new InvalidOperationException($"WGL 离屏窗口类注册失败(err={Marshal.GetLastPInvokeError()})。");
            }
            nint hwnd = GLNative.CreateWindowExW(0, OffscreenClassName, "", 0, 0, 0, 1, 1,
                HwndMessage, nint.Zero, nint.Zero, nint.Zero);
            if (hwnd == nint.Zero)
                throw new InvalidOperationException($"WGL 离屏窗口创建失败(err={Marshal.GetLastPInvokeError()})。");
            // 诊断（LINGFAN_WGL_DIAG=1）：后台看门狗探活窗口——死亡即倒出消息流水与时刻（定位外部销毁）。
            if (Environment.GetEnvironmentVariable("LINGFAN_WGL_DIAG") == "1")
            {
                uint creatorTid = GLNative.GetCurrentThreadId();
                Console.Error.WriteLine($"[WGL-DIAG] CreateHiddenWindow：HWND=0x{hwnd:X} 托管线程={Environment.CurrentManagedThreadId} 原生线程={creatorTid}");
                nint watched = hwnd;
                var t = new Thread(() =>
                {
                    while (GLNative.IsWindow(watched) != 0) Thread.Sleep(100);
                    Console.Error.WriteLine($"[WGL-DIAG] 看门狗：离屏窗口 0x{watched:X} 已死亡 tick={Environment.TickCount64} 创建原生线程={creatorTid}");
                    DumpMsgLog();
                }) { IsBackground = true };
                t.Start();
            }
            return hwnd;
        }
        finally
        {
            if (namePtr != nint.Zero) Marshal.FreeHGlobal(namePtr);
        }
    }

    private static nint StaticWndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        // 诊断（LINGFAN_WGL_DIAG=1）：抓销毁类消息——定位「谁在播放中销毁了离屏窗口」。
        // WM_DESTROY=0x0002 WM_CLOSE=0x0010 WM_QUERYENDSESSION=0x0011 WM_ENDSESSION=0x0016 WM_NCDESTROY=0x0082
        if ((msg == 0x0002 || msg == 0x0010 || msg == 0x0011 || msg == 0x0016 || msg == 0x0082) &&
            Environment.GetEnvironmentVariable("LINGFAN_WGL_DIAG") == "1")
            Console.Error.WriteLine($"[WGL-DIAG] 离屏窗口收到 msg=0x{msg:X} HWND=0x{hWnd:X} 线程={Environment.CurrentManagedThreadId}\n{Environment.StackTrace}");
        // 诊断：全消息流水（环形缓冲，看门狗在窗口死亡时倒出——定位窗口死前收到的最后消息）。
        if (Environment.GetEnvironmentVariable("LINGFAN_WGL_DIAG") == "1")
        {
            int idx = System.Threading.Interlocked.Increment(ref _msgLogIdx) - 1;
            _msgLog[idx % _msgLog.Length] =
                $"{Environment.TickCount64} msg=0x{msg:X} w=0x{wParam:X} l=0x{lParam:X} tid={Environment.CurrentManagedThreadId}";
        }
        return GLNative.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    // 诊断消息环形缓冲（仅 LINGFAN_WGL_DIAG=1 时写入）。
    private static readonly string?[] _msgLog = new string?[256];
    private static int _msgLogIdx;

    /// <summary>倒出离屏窗口最近收到的消息（诊断绑定失败时窗口是否已被外部销毁）。</summary>
    internal static void DumpMsgLog()
    {
        int end = System.Threading.Volatile.Read(ref _msgLogIdx);
        for (int i = Math.Max(0, end - _msgLog.Length); i < end; i++)
            Console.Error.WriteLine($"[WGL-DIAG-MSG] {_msgLog[i % _msgLog.Length]}");
    }
}
