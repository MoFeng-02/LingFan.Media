using System.Runtime.InteropServices;
using System.Text;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.OpenHarmony;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using LingFan.Media.Outputs.OHAudio;
using LingFan.Media.Sources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.OpenHarmonyDecodeProbe;

/// <summary>
/// OpenHarmony 解码探针入口（NativeAOT 导出，经 NAPI 壳 dlsym 调用）。
/// 验证 OpenHarmony 后端在鸿蒙运行时的完整解码链路：
/// AVDemuxer 解封装 + AVCodec 视频/音频解码 + 无头帧消费。
/// </summary>
/// <remarks>
/// <para>导出函数返回 int 状态码，详情经 <c>probe_last_report</c> 取 UTF-8 报告串
/// （静态缓冲，调用方只读借用）。所有导出边界 catch 全部异常——托管异常穿透
/// UnmanagedCallersOnly 边界即进程中止。</para>
/// <para>判据（不虚报通过）：视频帧数达到素材期望、首帧含真实像素（亮度非全零）、
/// 自然 Ended、无致命错误。音频帧仅记录（素材可能无音轨）。</para>
/// </remarks>
public static class ProbeEntry
{
    private static byte[] s_report = new byte[8192];
    // 报告缓冲一经分配即钉扎（Pinned 句柄），指针跨原生调用稳定有效。
    private static GCHandle s_reportPin = GCHandle.Alloc(s_report, GCHandleType.Pinned);
    private static readonly object s_gate = new();

    /// <summary>运行解码探针（无头，帧计数判据）。</summary>
    /// <param name="pathPtr">媒体文件路径（UTF-8，NAPI 壳传入）。</param>
    /// <param name="timeoutSeconds">观察上限（秒）。</param>
    /// <returns>0=PASS；1=FAIL；2=素材缺失；3=平台/打开失败。</returns>
    [UnmanagedCallersOnly(EntryPoint = "probe_run")]
    public static int Run(nint pathPtr, int timeoutSeconds) => RunCore(pathPtr, timeoutSeconds, nint.Zero, false);

    /// <summary>运行解码探针并上屏（共享 RGBA 缓冲档，ArkTS PixelMap 渲染）。</summary>
    /// <param name="pathPtr">媒体文件路径（UTF-8）。</param>
    /// <param name="timeoutSeconds">观察上限（秒）。</param>
    /// <param name="window">保留参数（0；surface 直写路径已弃用）。</param>
    /// <returns>0=已启动；其余见 Run。</returns>
    [UnmanagedCallersOnly(EntryPoint = "probe_run_window")]
    public static int RunWindow(nint pathPtr, int timeoutSeconds, nint window) => RunCore(pathPtr, timeoutSeconds, window, true);

    private static int RunCore(nint pathPtr, int timeoutSeconds, nint window, bool publish)
    {
        try
        {
            string? path = Marshal.PtrToStringUTF8(pathPtr);
            if (string.IsNullOrEmpty(path))
            {
                SetReport("素材路径为空");
                return 2;
            }
            if (!File.Exists(path) || new FileInfo(path).Length == 0)
            {
                // 沙箱 files 目录对 hdc shell 不可写：素材经 /data/local/tmp 中转，
                // 应用进程（属主）自行拷入沙箱（跨目录 rename 不可行，必须拷贝）。
                const string staging = "/data/local/tmp/m1.mp4";
                if (File.Exists(staging))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.Copy(staging, path, overwrite: true);
                }
            }
            if (!File.Exists(path) || new FileInfo(path).Length == 0)
            {
                SetReport($"素材缺失: {path}");
                return 2;
            }
            return RunAsync(path!, timeoutSeconds > 0 ? timeoutSeconds : 120, publish).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            SetReport($"探针异常: {ex}");
            return 1;
        }
    }

    /// <summary>RGBA 缓冲指针（NAPI 壳用）。</summary>
    /// <returns>钉扎缓冲指针。</returns>
    [UnmanagedCallersOnly(EntryPoint = "probe_frame_ptr")]
    public static nint FramePtr() => ProbeSurface.BufferPtr;

    /// <summary>帧宽。</summary>
    /// <returns>宽。</returns>
    [UnmanagedCallersOnly(EntryPoint = "probe_frame_w")]
    public static int FrameW() => ProbeSurface.Width;

    /// <summary>帧高。</summary>
    /// <returns>高。</returns>
    [UnmanagedCallersOnly(EntryPoint = "probe_frame_h")]
    public static int FrameH() => ProbeSurface.Height;

    /// <summary>帧序号。</summary>
    /// <returns>序号。</returns>
    [UnmanagedCallersOnly(EntryPoint = "probe_frame_seq")]
    public static long FrameSeq() => ProbeSurface.FrameSeq;

    /// <summary>取最近一次报告（UTF-8 静态缓冲，调用方只读借用，不得释放）。</summary>
    /// <returns>报告字符串指针。</returns>
    [UnmanagedCallersOnly(EntryPoint = "probe_last_report")]
    public static nint LastReport()
    {
        lock (s_gate)
        {
            return s_reportPin.IsAllocated ? s_reportPin.AddrOfPinnedObject() : nint.Zero;
        }
    }

    /// <summary>平台自检：返回 1 表示当前运行时被识别为 OpenHarmony（经后端公开面）。</summary>
    /// <returns>平台判定结果。</returns>
    [UnmanagedCallersOnly(EntryPoint = "probe_platform")]
    public static int Platform()
    {
        try
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddLingFanMedia().AddOpenHarmony();
            using var sp = services.BuildServiceProvider();
            var backend = sp.GetRequiredService<OpenHarmonyBackend>();
            return backend.IsSupportedAsync().GetAwaiter().GetResult() ? 1 : 0;
        }
        catch (Exception)
        {
            return -1;
        }
    }

    private static async Task<int> RunAsync(string path, int timeoutSeconds, bool publish)
    {
        var log = new StringBuilder();
        void Log(string line)
        {
            log.AppendLine(line);
            Console.WriteLine(line); // hilog 经 stdout 可见
        }

        Log($"=== LingFan.Media OpenHarmony 解码探针 ===");
        Log($"素材: {path} ({new FileInfo(path).Length} bytes) 上屏={(publish ? "开" : "关")}");

        var services = new ServiceCollection();
        // 日志双通道：控制台（hilog 可见）+ 内存收集（随报告返回，定位管线内部告警）。
        var logSink = new CollectingLoggerProvider(log);
        services.AddLogging(b => b
            .AddSimpleConsole(o => o.SingleLine = true)
            .AddProvider(logSink)
            .SetMinimumLevel(LogLevel.Debug));
        // 上屏档：解码帧经事件通道入共享 RGBA 缓冲（ArkTS PixelMap 渲染），渲染器仍 NoOp。
        services.AddLingFanMedia()
            .AddOpenHarmony()
            .AddHeadlessRenderer()
            .AddOHAudioOutput();

        await using var sp = services.BuildServiceProvider();
        // 平台判定经后端入口公开面（探测结果与内部门控同源）。
        var backend = sp.GetRequiredService<OpenHarmonyBackend>();
        bool isOhos = await backend.IsSupportedAsync();
        Log($"平台判定: OpenHarmony={isOhos}");
        if (!isOhos)
        {
            SetReport(log.ToString());
            return 3;
        }
        var player = sp.GetRequiredService<IMediaPlayer>();
        // 上屏档走 RealTime（渲染器按 PTS 节奏呈现）；无头档 Fastest 尽快解码验证正确性。
        player.Mode = publish ? ProcessingMode.RealTime : ProcessingMode.Fastest;

        long videoFrames = 0, audioFrames = 0, audioSamples = 0;
        int _presentErrorLogged = 0;
        long firstFrameLumaSum = -1;
        int firstWidth = 0, firstHeight = 0;
        string firstFormat = "";
        bool ended = false;
        string? fatal = null;

        player.StateChanged += (_, e) =>
        {
            if (e.NewState == MediaState.Ended) ended = true;
            if (e.NewState == MediaState.Error) fatal ??= "状态进入 Error";
        };
        player.ErrorOccurred += (_, e) => fatal ??= $"{e.ErrorCode}: {e.Message} ({e.Exception?.GetType().Name}: {e.Exception?.Message})";
        player.VideoFrameAvailable += f =>
        {
            long n = Interlocked.Increment(ref videoFrames);
            if (n == 1)
            {
                firstWidth = f.Width;
                firstHeight = f.Height;
                firstFormat = f.Format.ToString();
                firstFrameLumaSum = SampleLuma(f);
            }
            // 上屏档：事件通道转 RGBA 入共享缓冲（ArkTS PixelMap 渲染）。
            // 回调内任何异常不得穿透管线线程：捕获记日志（首帧记异常详情）。
            if (publish)
            {
                try { ProbeSurface.Publish(f); }
                catch (Exception ex)
                {
                    if (Interlocked.CompareExchange(ref _presentErrorLogged, 1, 0) == 0)
                        Log($"上屏异常: {ex.GetType().Name}: {ex.Message}");
                }
            }
        };
        player.AudioDataAvailable += f =>
        {
            Interlocked.Increment(ref audioFrames);
            Interlocked.Add(ref audioSamples, f.FrameCount);
        };

        try
        {
            await player.OpenAsync(new FileMediaSource(path));
        }
        catch (Exception ex)
        {
            Log($"打开失败: {ex.Message}");
            SetReport(log.ToString());
            return 3;
        }

        Log($"时长={player.Duration:g} 状态={player.State}");
        await player.PlayAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            while (!cts.IsCancellationRequested && !ended && player.State != MediaState.Error)
                await Task.Delay(500, cts.Token);
        }
        catch (OperationCanceledException) { }

        // 先采计数再停：Stop 会释放解码器，其汇总日志与计数须在释放前读取。
        long dropped = player.VideoDroppedFrames;
        await player.StopAsync();
        await player.DisposeAsync();

        Log($"videoFrames={videoFrames} first={firstWidth}x{firstHeight} {firstFormat} lumaSum={firstFrameLumaSum} surfacePublished={ProbeSurface.FrameSeq}");
        Log($"audioFrames={audioFrames} samples={audioSamples}");
        Log($"ended={ended} dropped={dropped} fatal={fatal ?? "none"}");

        // 判据（不虚报通过）：已呈现视频帧 + 同步层丢帧达到素材期望（m1.mp4 stts 合计 985 样本，
        // 手算自 MP4 box 解析，非实现自证）+ 首帧真实像素 + 自然 Ended + 无致命错误。
        // 丢帧计入是因音频为真实输出且设备为主时钟：设备时钟与墙钟有偏差时，同步层按主时钟
        // 丢弃迟到帧属正常行为，解码产出不缺（解码器汇总另行记录产帧）；丢帧未被吞掉而是如实计入 dropped。
        // 音频帧仅记录（素材可能无音轨；AAC 链路判据由解码器汇总与输出汇总另行收口）。
        const long expectedVideoFrames = 985;
        long presentedOrDropped = videoFrames + dropped;
        bool pass = presentedOrDropped >= expectedVideoFrames && firstFrameLumaSum > 0 && ended && fatal is null;
        Log($"expectedVideoFrames={expectedVideoFrames}");
        Log($"presentedOrDropped={presentedOrDropped}");
        Log(pass ? "VERDICT PASS" : "VERDICT FAIL");
        string report = log.ToString();
        SetReport(report);
        // 报告落盘：hilog 环形缓冲会被高频日志冲掉，文件是完整证据。
        try
        {
            string dir = Path.GetDirectoryName(path)!;
            File.WriteAllText(Path.Combine(dir, "probe-report.txt"), report);
        }
        catch (Exception) { /* 落盘失败不影响判定返回 */ }
        return pass ? 0 : 1;
    }

    /// <summary>首帧亮度抽样：软件帧取前 4096 字节求和（全零=黑帧/假解码）。</summary>
    private static long SampleLuma(VideoFrame frame)
    {
        if (frame.Resource is ISoftwareFrameResource sw)
        {
            var span = sw.ReadOnlyData.Span;
            int n = Math.Min(span.Length, 4096);
            long sum = 0;
            for (int i = 0; i < n; i++) sum += span[i];
            return sum;
        }
        return -1; // 非软件帧（本探针预期 CPU 路径）：如实报告
    }

    private static void SetReport(string text)
    {
        lock (s_gate)
        {
            int bytes = Encoding.UTF8.GetByteCount(text);
            if (bytes + 1 > s_report.Length)
            {
                s_reportPin.Free();
                s_report = new byte[bytes + 1];
                s_reportPin = GCHandle.Alloc(s_report, GCHandleType.Pinned);
            }
            Encoding.UTF8.GetBytes(text, 0, text.Length, s_report, 0);
            s_report[bytes] = 0;
        }
    }
}
