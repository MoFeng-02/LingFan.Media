using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.FFmpeg;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using LingFan.Media.Renderers.D3D11;
using LingFan.Media.Sources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ProbeShared;

namespace FfmpegPlaybackProbe;

// FfmpegPlaybackProbe 的FFmpeg 播放验证主段（Main：参数解析、播放与统计循环），部分类，由 Program.cs 按职责拆分，编译期等价。
internal static partial class Program
{
    private static async Task<int> Main(string[] args)
    {
        // ---- 全局异常/故障兜底（诊断用）----
        // 已知症状：预检通过后仍静默死亡、无 [FATAL]、无栈迹。最可能是解码 worker 线程上的原生 AV
        // （ffmpeg 在自有线程崩溃）或不被 Main 的 try/catch 捕获的故障。此处兜底打印，避免静默死。
        System.AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try
            {
                var ex = e.ExceptionObject as System.Exception;
                Console.Error.WriteLine($"[UNHANDLED] {(ex?.GetType().Name ?? e.ExceptionObject?.GetType().ToString())}: {ex?.Message}");
                Console.Error.WriteLine(ex?.StackTrace);
                Console.Error.WriteLine($"  IsTerminating={e.IsTerminating}");
            }
            catch { }
            finally { try { Console.Out.Flush(); Console.Error.Flush(); } catch { } }
        };
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            try
            {
                Console.Error.WriteLine($"[UNOBSERVED-TASK] {e.Exception.GetType().Name}: {e.Exception.Message}");
                Console.Error.WriteLine(e.Exception.StackTrace);
                e.SetObserved();
            }
            catch { }
            finally { try { Console.Out.Flush(); Console.Error.Flush(); } catch { } }
        };
        void Trace(string s) { Console.WriteLine($"  [trace] {s}"); Console.Out.Flush(); }

        bool verbose = args.Contains("-v") || args.Contains("--verbose");
        bool useHw = args.Contains("--hw");
        bool gpuRetain = args.Contains("--gpu-retain");
        bool gpuCopy = args.Contains("--gpu-copy");
        string? evidenceDir = ParseOption(args, "--evidence-dir");
        string? file = ParseOption(args, "--file") ?? ResolveDefaultMedia();

        Console.WriteLine("=== LingFan.Media FFmpeg 后端最小播放验证（生产链路） ===");
        if (file is null || !File.Exists(file))
        {
            Console.WriteLine($"找不到媒体文件：{file ?? "(null)"}");
            Console.WriteLine("请用 --file <路径> 指定。");
            return 2;
        }
        Console.WriteLine($"媒体文件      : {file}");
        Console.WriteLine($"视频渲染      : NoOp 无头渲染器（隔离上屏，专注解码链路）");
        Console.WriteLine($"硬件加速      : {(useHw ? "启用 D3D11VA（另注册 D3D11 设备上下文供解码器取设备，仍不上屏）" : "禁用（纯软件解码，验证后端基础链路）")}");
        Console.WriteLine($"日志级别      : {(verbose ? "Debug" : "Information")}");
        Console.WriteLine($"原生库路径    : AppContext.BaseDirectory（FFmpegOptions.FFmpegLibraryPath，LGPL 可替换）");
        Console.WriteLine();

        // ---- FFmpeg 原生库预检（调试用）----
        // 目的：自写原生绑定在后端初始化时才真正加载原生 DLL，
        // 一旦失败（缺运行库 / ABI 不匹配 / 依赖解析失败）表现为「只打印头部 + 静默退出码 127」，
        // 毫无诊断信息。此处显式按依赖顺序加载并报告真实 Win32 错误码，把静默死亡变成可读错误。
        string ffmpegDir = AppContext.BaseDirectory;
        Console.WriteLine($"FFmpeg 原生库预检（目录: {ffmpegDir}）:");
        string[] coreLibs = { "avutil-60", "swresample-6", "swscale-9", "avcodec-62", "avformat-62" };
        bool nativeOk = true;
        foreach (var lib in coreLibs)
        {
            string dll = Path.Combine(ffmpegDir, lib + ".dll");
            if (!File.Exists(dll))
            {
                Console.WriteLine($"  [缺失] {lib}.dll —— 文件不存在于上述目录");
                nativeOk = false;
                continue;
            }
            if (NativeLibrary.TryLoad(dll, out _))
            {
                Console.WriteLine($"  [OK]   {lib}.dll 已加载");
            }
            else
            {
                int le = Marshal.GetLastWin32Error();
                string msg = le != 0 ? new Win32Exception(le).Message : "未知（可能为 ABI/版本不兼容）";
                Console.WriteLine($"  [失败] {lib}.dll —— Win32 0x{le:X8}: {msg}");
                nativeOk = false;
            }
        }
        if (!nativeOk)
        {
            Console.WriteLine();
            Console.WriteLine("FFmpeg 原生库加载失败。可能原因：");
            Console.WriteLine("  1) 目标机是否安装 Microsoft Visual C++ 2015-2022 Redistributable (x64)（vcruntime140.dll 等）；");
            Console.WriteLine("  2) ThirdParty/ffmpeg 共享 DLL 版本是否在 8.x–9.0 范围（avutil 60/61）；");
            Console.WriteLine("  3) FFmpegOptions.FFmpegLibraryPath 是否指向含上述 DLL 的目录。");
            return 3;
        }

        // ---- 自绑定原生库核验 ----
        // 自写原生绑定按带版本号名（如 avutil-60.dll / libavutil.so.60）加载，并通过
        // NativeLibrary.SetDllImportResolver 把 [LibraryImport("avutil")] 等解析到已加载句柄，无需文件系统别名。
        // 上一步 NativeLibrary.TryLoad 成功已证明文件可加载且依赖可解析；真正的绑定与版本门禁在 FFmpeg 后端
        // 构造时执行（FF.Initialize -> avutil_version() 校验 8.x / 9.0），失败时由下方 [FATAL] 捕获并打印可读错误。
        Console.WriteLine("  自绑定加载将在后端初始化时进行（见 OpenAsync 前的诊断输出）。");

        Console.WriteLine("  FFmpeg 原生库预检通过。");
        Console.WriteLine();

        Trace("DI：开始构建 ServiceCollection");
        var services = new ServiceCollection();
        services.AddLogging(b => b
            .AddSimpleConsole(o =>
            {
                o.SingleLine = true;
                o.TimestampFormat = "[HH:mm:ss.fff] ";
            })
            .SetMinimumLevel(verbose ? LogLevel.Debug : LogLevel.Information));
        Trace("DI：AddLogging OK");

        // 仅注册 FFmpeg 后端（与 MediaFoundation 解耦）。FFmpegLibraryPath 指向输出目录——
        // 构建目标 CopyFFmpegNative 会把合规的共享 DLL 复制到此，运行时动态加载。
        var builder = services.AddLingFanMedia()
            .AddFFmpeg(o =>
            {
                o.FFmpegLibraryPath = AppContext.BaseDirectory;
                o.LogLevel = verbose ? 32 /* AV_LOG_DEBUG */ : 16 /* AV_LOG_ERROR */;
            })
            .AddSilentAudioOutput();
        Trace("DI：AddLingFanMedia + AddFFmpeg + AddSilentAudioOutput OK");

        // --hw：只为拿到 IGpuDeviceContext（窗口无关的共享 ID3D11Device），供 FFmpeg D3D11VA 取设备。
        // 注册顺序有意为之：D3D11 在前、无头渲染器在后 —— 后注册者赢得 IVideoRendererFactory，
        // 于是「呈现走 NoOp（无窗口、不上屏）」与「解码走 D3D11VA 零拷贝」两件事同时成立。
        // 这依赖 AddD3D11Renderer 里 IGpuDeviceContext 由具体类型 D3D11RendererFactory 派生
        // （而非从 IVideoRendererFactory 强转），否则此处会 InvalidCastException。
        if (useHw)
        {
            builder.AddD3D11Renderer();
            Trace("DI：AddD3D11Renderer OK（--hw）");
        }
        builder.AddHeadlessRenderer();
        Trace("DI：AddHeadlessRenderer OK");

        await using var sp = services.BuildServiceProvider();
        Trace("DI：BuildServiceProvider OK");
        var player = sp.GetRequiredService<IMediaPlayer>();
        Trace("DI：GetRequiredService<IMediaPlayer> OK");

        // --gpu-retain：GPU 帧所有权验收（回调内 TryClone 跨回调零拷贝持有，探针共享底座实现）。
        GpuRetainChecker? retainChecker = gpuRetain ? new GpuRetainChecker(player) : null;

        // --gpu-copy：GPU 帧独立副本验收（回调内 TryCopy，比较原始像素并在原帧归还后复验）。
        GpuCopyChecker? copyChecker = gpuCopy ? new GpuCopyChecker(player, evidenceDir) : null;

        bool copyOk = true;

        // ---- 视频观测量 ----
        long videoFrames = 0;          // 累计交付（呈现）帧数
        long gpuZeroCopyFrames = 0;    // 其中 GPU 纹理（零拷贝）帧数
        long firstVideoWallMs = -1;
        var sw = new Stopwatch();

        // ---- 音频观测量（确认音频也经 ffmpeg 解码）----
        long audioFrames = 0;

        player.VideoFrameAvailable += f =>
        {
            Interlocked.Increment(ref videoFrames);
            if (firstVideoWallMs < 0) firstVideoWallMs = sw.ElapsedMilliseconds;
            if (f.Resource is IGpuTextureResource) Interlocked.Increment(ref gpuZeroCopyFrames);
        };
        player.AudioDataAvailable += _ => Interlocked.Increment(ref audioFrames);

        try
        {
            var source = new FileMediaSource(file);
            sw.Start();
            Trace("OpenAsync 开始");
            await player.OpenAsync(source, CancellationToken.None);
            Trace($"OpenAsync 完成 ({sw.Elapsed.TotalSeconds:F2}s)");
            double openSec = sw.Elapsed.TotalSeconds;

            var duration = player.Duration;
            Console.WriteLine();
            Console.WriteLine($"OpenAsync 耗时: {openSec:F2}s   Duration={duration:g}   " +
                              $"VideoTracks={player.Session?.VideoTracks.Count ?? 0}   " +
                              $"AudioTracks={player.Session?.AudioTracks.Count ?? 0}");
            Console.WriteLine($"视频编码      : {player.Session?.VideoTracks.FirstOrDefault()?.VideoCodec}   " +
                              $"音频编码: {player.Session?.AudioTracks.FirstOrDefault()?.AudioCodec}");

            if (duration <= TimeSpan.Zero)
            {
                Console.WriteLine("Duration 为 0，后端未查到容器时长，后续判定不可靠。");
                duration = TimeSpan.FromSeconds(40);
            }

            Trace("PlayAsync 开始");
            await player.PlayAsync();
            Trace("PlayAsync 返回");
            Console.WriteLine();
            Console.WriteLine("  t(s)    pos(s)   videoFrames  gpuZeroCopy   audioFrames   state");
            Console.WriteLine("  ------  -------  -----------  -----------  -----------  -----------");

            long prevV = 0, prevG = 0, prevA = 0;
            double limitSec = duration.TotalSeconds + 3.0;
            while (sw.Elapsed.TotalSeconds < limitSec && player.State != MediaState.Stopped)
            {
                await Task.Delay(SampleInterval);
                long curV = Interlocked.Read(ref videoFrames);
                long curG = Interlocked.Read(ref gpuZeroCopyFrames);
                long curA = Interlocked.Read(ref audioFrames);
                Console.WriteLine($"  {sw.Elapsed.TotalSeconds,6:F1}  {player.Position.TotalSeconds,7:F02}  " +
                                  $"{curV,11}  {curG,11}  {curA,11}  {player.State,-11}");
                prevV = curV; prevG = curG; prevA = curA;
            }

            double totalWall = sw.Elapsed.TotalSeconds;
            await player.StopAsync(CancellationToken.None);

            Console.WriteLine();
            Console.WriteLine("=== 汇总 ===");
            Console.WriteLine($"  容器时长          : {duration.TotalSeconds:F2}s");
            Console.WriteLine($"  墙钟总耗时        : {totalWall:F2}s");
            Console.WriteLine($"  最终播放位置      : {player.Position.TotalSeconds:F2}s");
            Console.WriteLine($"  视频帧(交付)      : {Interlocked.Read(ref videoFrames)}");
            Console.WriteLine($"  GPU零拷贝帧       : {Interlocked.Read(ref gpuZeroCopyFrames)}");
            Console.WriteLine($"  视频丢帧          : {player.VideoDroppedFrames}");
            Console.WriteLine($"  音频帧            : {Interlocked.Read(ref audioFrames)}");
            if (firstVideoWallMs > 0)
                Console.WriteLine($"  首帧视频墙钟      : {firstVideoWallMs / 1000.0:F2}s");

            Console.WriteLine();
            Console.WriteLine("=== 判定 ===");
            long vf = Interlocked.Read(ref videoFrames);
            if (vf < 30)
                Console.WriteLine($"  视频帧数过少({vf})：解码链路可能未跑通，检查上方 [FFmpeg] 解码器日志。");
            else
                Console.WriteLine("  视频解码链路跑通（帧数覆盖时长）。");
            if (useHw)
            {
                long gz = Interlocked.Read(ref gpuZeroCopyFrames);
                if (gz > 0)
                    Console.WriteLine($"  D3D11VA 零拷贝生效：{gz}/{vf} 帧为 GPU 纹理（未读回系统内存）。");
                else
                    Console.WriteLine("  --hw 下零拷贝帧为 0：D3D11VA 未生效（可能设备不可用或回落软件，见解码器日志硬件加速=False）。");
            }
            else
            {
                Console.WriteLine("  （未启用 --hw：本跑为软件解码，验证后端基础链路。零拷贝需加 --hw。）");
            }
            Console.WriteLine();

            retainChecker?.PrintReport();
            copyOk = copyChecker?.PrintReport() ?? true;
        }
        catch (Exception ex)
        {
            Console.WriteLine();
            Console.WriteLine($"[FATAL] {ex.GetType().Name}: {ex.Message}");
            Console.WriteLine(ex.StackTrace);
            return 1;
        }
        finally
        {
            retainChecker?.Dispose();
            copyChecker?.Dispose();
            await player.DisposeAsync();
            await Task.Delay(500);
        }

        Console.WriteLine("=== 诊断完成。把以上输出整段贴回即可定位。 ===");
        return copyOk ? 0 : 1;
    }

}
