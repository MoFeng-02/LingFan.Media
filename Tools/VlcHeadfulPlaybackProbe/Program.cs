using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.VLCNative;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using LingFan.Media.Outputs.Wasapi;
using LingFan.Media.Renderers.D3D11;
using LingFan.Media.Sources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ProbeShared;

namespace VlcHeadfulPlaybackProbe;

/// <summary>
/// VLC 后端的有头（Headful）全链路验证程序：真实 D3D11 SwapChain 上屏（GPU Present）与真实 WASAPI 出声，
/// 二者共用同一个 MediaPlayer 与 VLC 解码链（经 SetVideoCallbacks 内存捕获 BGRA32 帧）。
/// </summary>
/// <remarks>
/// <para>VLC 引擎内部一体化完成解封装与解码，通过 <c>SetVideoCallbacks</c> 把已解码的 BGRA32 帧推给管线。
/// 因此 VLC 路径始终交付 CPU 内存帧，不存在 GPU 零拷贝；上屏由 D3D11Renderer 经 CopyResource 快路径
/// 上传纹理完成。</para>
/// <para><c>--vout=dummy</c>（<c>VLCOptions.Headless=true</c>）禁止 VLC 自建原生窗口，视频帧经回调全部交给
/// 本管线，由 D3D11Renderer 的 Present Sink 上屏。区别于 <c>--no-video</c>（会停止解码），Headless 仅屏蔽
/// VLC 自有绘图。</para>
/// <para>两套有头测试场景：</para>
/// <list type="bullet">
///   <item>默认（软件解码有头）：不加 <c>--hw</c>。VLC 软件解码得到 BGRA32 软件帧，经 D3D11 上传上屏；
///        真实 WASAPI 出声，开启 <c>LINGFAN_CLOCK_AUDIO_POS=1</c> 后主时钟由音频设备硬件游标驱动。</item>
///   <item><c>--hw</c>（VLC 内部硬解有头）：VLC 内部走 D3D11VA 硬解，但回调仍交付 CPU BGRA32；
///        上屏与时钟口径同上。</item>
/// </list>
/// <para>隔离变量开关：<c>--no-video</c>/<c>--no-audio</c>/<c>--visible</c>/
/// <c>--exclusive</c>/<c>--polling</c>/<c>--audio-warmup</c>/<c>--category</c>/<c>--full</c>/<c>--no-replay</c>。</para>
/// <para>窗口与 P/Invoke 使用 <c>[LibraryImport]</c> 以满足 AOT 要求，帧落盘实现零第三方依赖。</para>
/// <para>原生 libvlc 随输出目录自带分发，启动期定位并前置进当前进程 PATH，使原生加载器稳定找到 libvlc.dll。</para>
/// </remarks>
[SupportedOSPlatform("windows")]
internal static partial class Program
{
    private const int DefaultWindowW = 640;
    private const int DefaultWindowH = 480;
    /// <summary>DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = (HANDLE)-4。</summary>
    private static readonly IntPtr DpiAwarePerMonitorV2 = new(-4);

    private static async Task<int> Main(string[] args)
    {
        try
        {
            // 必须在创建任何窗口之前调用，避免 DWM 非整数倍位图拉伸造成摩尔纹。
            if (!HasFlag(args, "--no-dpi-aware"))
            {
                bool ok = NativeMethods.SetProcessDpiAwarenessContext(DpiAwarePerMonitorV2);
                if (!ok)
                    Console.WriteLine($"[HEADFUL-DPI] SetProcessDpiAwarenessContext 失败(err={Marshal.GetLastPInvokeError()})；" +
                                      "可能已由 manifest 设定，或系统 <Win10 1703。");
            }
            else
            {
                Console.WriteLine("[HEADFUL-DPI] --no-dpi-aware：进程保持 DPI 非感知（DWM 位图拉伸对照组）。");
            }

            // VLC 原生库定位：必须在解析 VLC 后端单例之前把 libvlc 目录前置 PATH，
            // 使原生加载器（LoadLibrary 搜 PATH）稳定找到 libvlc.dll。
            Console.WriteLine("VLC 原生库定位:");
            string? vlcDir = LocateLibVlc();
            if (vlcDir is null)
            {
                Console.WriteLine("  [失败] 未找到原生 libvlc.dll（原生包未随输出分发，且系统也未安装 VLC）。");
                Console.WriteLine("         请确认探针工程已引用 VLC 原生包，或在系统中安装 VLC。");
                return 3;
            }
            var existingPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            if (existingPath.IndexOf(vlcDir, StringComparison.OrdinalIgnoreCase) < 0)
                Environment.SetEnvironmentVariable("PATH", vlcDir + Path.PathSeparator + existingPath);
            Console.WriteLine($"  [OK]   libvlc 目录(已前置 PATH): {vlcDir}");
            Console.WriteLine();

            return await RunAsync(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[FATAL] {ex.GetType().Name}: {ex.Message}");
            Console.Error.WriteLine(ex.StackTrace);
            return 2;
        }
    }



}
