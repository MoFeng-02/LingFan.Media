using AppleHeadlessProbe.Args;
using AppleHeadlessProbe.Evidence;
using AppleHeadlessProbe.Ownership;
using AppleHeadlessProbe.Verdict;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.Apple;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using LingFan.Media.Renderers.Metal;
using LingFan.Media.Sources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ProbeShared;

namespace AppleHeadlessProbe;

/// <summary>
/// Apple（macOS）无头探针：Apple 后端（AVAssetReader 解封装 + VideoToolbox 解码 + Apple 音频解码）
/// + 无头帧消费 + CoreAudio(AudioUnit) 输出，产出结构化证据包（日志/状态流/指标/抽帧/判定，
/// 可选全片原始录制供 CI 内 ffmpeg 合成完整播放录像）。
/// </summary>
/// <remarks>
/// <para>用法：<c>dotnet run --project Tools/AppleHeadlessProbe -- --file /abs/m1.mp4 --evidence-dir /abs/out [--record-raw] [--timeout 120] [--save-every 25] [-v]</c></para>
/// <para>退出码：0=判定 PASS；1=判定 FAIL；2=素材缺失/参数缺失；3=平台不支持或打开失败。</para>
/// <para>判据（像素级，不虚报通过）：视频帧输出 + 首帧含真实像素 + 自然 Ended + 无致命错误 + 时钟推进；
/// 音频回调仅记录不门禁（素材可能无音轨）。渲染上屏（CAMetalLayer）不在本探针范围——
/// CI 无显示器，上屏验证由有头路径另行覆盖。</para>
/// </remarks>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        var options = ProbeOptions.Parse(args);
        if (options is null)
        {
        Console.WriteLine("用法: --file <媒体文件> --evidence-dir <证据目录> [--record-raw] [--timeout 秒] [--save-every N] [--max-frames N] [--gpu-retain] [--gpu-copy] [--carrier-check] [-v]");
            return 2;
        }
        if (!OperatingSystem.IsMacOS())
        {
            Console.WriteLine("本探针仅适用于 macOS（Apple 后端 + CoreAudio 输出）。iOS 档另行覆盖。");
            return 3;
        }
        if (!File.Exists(options.File))
        {
            Console.WriteLine($"找不到媒体文件：{options.File}");
            return 2;
        }

        Directory.CreateDirectory(options.EvidenceDir);
        var manifest = ProbeManifest.Create(options.File, options.RecordRaw, options.SaveEvery);
        manifest.WriteTo(Path.Combine(options.EvidenceDir, "manifest.json"));

        Console.WriteLine("=== LingFan.Media Apple 无头探针（Apple 后端 + 无头帧消费 + CoreAudio）===");
        Console.WriteLine($"素材          : {manifest.File} ({manifest.FileBytes} bytes, sha256={manifest.FileSha256})");
        Console.WriteLine($"证据目录      : {Path.GetFullPath(options.EvidenceDir)}");
        Console.WriteLine($"观察上限      : {options.TimeoutSeconds}s（自然 Ended 优先）");
        Console.WriteLine($"抽帧          : 每 {options.SaveEvery} 帧一张，上限 {options.MaxSavedFrames}");
        Console.WriteLine($"原始录制      : {(options.RecordRaw ? "开（record/playback.rgba，CI 内 ffmpeg 合成）" : "关")}");
        Console.WriteLine();

        // 承载契约自检（真实原生对象，独立于播放）：IOSurface/CVPixelBuffer/MetalTexture 中立承载。
        bool carrierOk = !options.CarrierCheck || CarrierOwnershipCheck.Run();

        var services = new ServiceCollection();
        services.AddLogging(b => b
            .AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "[HH:mm:ss.fff] "; })
            .SetMinimumLevel(options.Verbose ? LogLevel.Debug : LogLevel.Information));

        // 装配：Apple 后端（解封装+视频+音频解码工厂）+ Metal 渲染器（提供 IOSurface 零拷贝生产者/设备上下文）
        // + 无头渲染覆盖（帧经事件输出，最后注册者胜出）+ CoreAudio 真实输出。
        // AddMetalRenderer 在 Apple 运行时注册 MetalGpuFrameProducer——解码器默认走零拷贝，
        // 生产者预检/导入失败自动回落 CPU 软拷贝（零拷贝是默认选择，CPU 是兜底）。
        services.AddLingFanMedia()
            .AddApple()
            .AddMetalRenderer()
            .AddHeadlessRenderer()
            .AddSilentAudioOutput(); // 诊断档：静音输出隔离音频原生段（SIGABRT 在预滚动等待期，音频渲染线程已活跃）

        await using var sp = services.BuildServiceProvider();
        var player = sp.GetRequiredService<IMediaPlayer>();

        // GPU 帧所有权验收：管线 Metal 帧（MetalIOSurfaceTextureResource）跨回调零拷贝持有。
        GpuRetainChecker? retainChecker = options.GpuRetain ? new GpuRetainChecker(player) : null;

        // GPU 帧独立副本验收：TryCopy 产物不引用解码池，副本可跨回调读取。
        GpuCopyChecker? copyChecker = options.GpuCopy ? new GpuCopyChecker(player, options.EvidenceDir) : null;

        using var frames = new FrameEvidence(options.EvidenceDir, options.SaveEvery, options.MaxSavedFrames, options.RecordRaw);
        using var session = new SessionEvidence(options.EvidenceDir);
        long audioCallbacks = 0, audioSamples = 0;

        session.Attach(player);
        player.VideoFrameAvailable += frames.OnFrame;
        player.AudioDataAvailable += f =>
        {
            Interlocked.Increment(ref audioCallbacks);
            Interlocked.Add(ref audioSamples, f.FrameCount);
        };

        try
        {
            await player.OpenAsync(new FileMediaSource(options.File));
        }
        catch (Exception ex) when (ex is MediaBackendUnsupportedException or PlatformNotSupportedException)
        {
            Console.WriteLine($"[失败] 打开素材失败：{ex.Message}");
            return 3;
        }

        Console.WriteLine($"时长={player.Duration:g} 状态={player.State}");
        Console.WriteLine("[PROBE] 即将 PlayAsync");
        await player.PlayAsync();
        Console.WriteLine($"[PROBE] PlayAsync 完成 状态={player.State}");

        bool timedOut = false;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(options.TimeoutSeconds));
        try
        {
            while (!cts.IsCancellationRequested && !session.Ended && player.State != MediaState.Error)
            {
                await Task.Delay(1000, cts.Token);
                session.Sample(player, frames.Observed, Interlocked.Read(ref audioCallbacks));
                Console.WriteLine($"  t={player.Position:g} 帧={frames.Observed} 音频回调={audioCallbacks} 丢帧={player.VideoDroppedFrames}");
            }
        }
        catch (OperationCanceledException)
        {
            timedOut = !session.Ended;
        }

        session.Sample(player, frames.Observed, Interlocked.Read(ref audioCallbacks));
        var verdict = VerdictEvaluator.Evaluate(frames, session, player, Interlocked.Read(ref audioCallbacks), timedOut);

        await player.StopAsync();
        // 所有权报告须在播放器/设备释放前收尾：末尾克隆的释放会 objc_release 纹理与 IOSurface。
        bool retainOk = true;
        if (retainChecker is not null)
        {
            retainChecker.PrintReport();
            var (cloned, _, released, fail) = retainChecker.Counts;
            retainOk = fail == 0 && cloned > 0 && cloned == released;
            retainChecker.Dispose();
        }
        bool copyOk = copyChecker?.PrintReport() ?? true;
        copyChecker?.Dispose();
        await player.DisposeAsync();

        verdict.WriteTo(Path.Combine(options.EvidenceDir, "verdict.json"));
        Console.WriteLine();
        Console.WriteLine("=== 判定 ===");
        foreach (var (name, ok) in verdict.Checks)
            Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {name}");
        foreach (string reason in verdict.Reasons)
            Console.WriteLine($"  原因: {reason}");
        Console.WriteLine($"视频帧={verdict.VideoFrames}（GPU零拷贝={verdict.GpuFrames} CPU软拷贝={verdict.CpuFrames}） 音频回调={verdict.AudioCallbacks}(采样 {audioSamples}) 丢帧={verdict.DroppedFrames} 抽帧={verdict.SavedPng} 录制帧={verdict.RecordedFrames}");
        if (options.CarrierCheck) Console.WriteLine($"承载自检: {(carrierOk ? "PASS" : "FAIL")}");
        if (options.GpuRetain) Console.WriteLine($"所有权验收: {(retainOk ? "PASS" : "FAIL")}");
        if (options.GpuCopy) Console.WriteLine($"独立副本验收: {(copyOk ? "PASS" : "FAIL")}");
        bool pass = verdict.Pass && carrierOk && retainOk && copyOk;
        Console.WriteLine(pass ? "总判定: PASS" : "总判定: FAIL");
        return pass ? 0 : 1;
    }
}
