using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.FFmpeg;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using LingFan.Media.Outputs.Wasapi;
using LingFan.Media.Renderers.D3D11;
using LingFan.Media.Sources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ProbeShared;

namespace FfmpegHeadfulPlaybackProbe;

/// <summary>
/// 最小可验证程序 <b>ffmpeg 有头（Headful）全链路</b>——参照 <c>HeadfulPlaybackProbe</c>（MF 最小有头），
/// 把后端换成 <b>FFmpeg</b>：真实 D3D11 SwapChain 上屏（GPU Present）+ 真实 WASAPI 出声，二者共用真实
/// MediaPlayer + 真实 FFmpeg 解码（HEVC 等 MF 后端在桌面进程不可达的编码经此验证）。
/// </summary>
/// <remarks>
/// <para>提供两套有头测试场景（与 MF 的 HeadfulPlaybackEndToEndTests 两个 Fact 对应）：</para>
/// <list type="bullet">
///   <item><b>测试 1（默认，软件解码有头）</b>：不加 <c>--hw</c>。FFmpeg 走 CPU 解码（NV12 软件帧）-> D3D11 上传上屏；
///        真实 WASAPI 出声；开启 <c>LINGFAN_CLOCK_AUDIO_POS=1</c> -> 主时钟由<b>音频设备硬件游标</b>驱动。</item>
///   <item><b>测试 2（<c>--hw</c>，D3D11VA 零拷贝有头）</b>：FFmpeg 走 D3D11VA 硬解 -> GPU 纹理（零拷贝）-> D3D11 直接
///        拷贝上屏；真实 WASAPI 出声；同样硬件游标严格时钟。验证 ffmpeg 后端在 HEVC 上真零拷贝 + 严格时钟。</item>
/// </list>
/// <para>隔离变量（同 MF）：<c>--no-video</c>（只验 WASAPI 出声）、<c>--no-audio</c>（只验 D3D11 上屏）、
/// <c>--visible</c>（真正可见窗口）、<c>--exclusive</c>/<c>--polling</c>/<c>--audio-warmup</c>/<c>--category</c>
/// （WASAPI 模式对照）、<c>--full</c>（播到自然 Ended 并验证重播无缝）。</para>
/// <para>窗口与 P/Invoke 用 <c>[LibraryImport]</c>（AOT 合规），帧落盘零依赖（与 MF 探针同款）。</para>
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
            // 必须在创建任何窗口之前（同 MF 探针，避免 DWM 非整数倍位图拉伸造摩尔纹）。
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
