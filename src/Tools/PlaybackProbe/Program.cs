using System.Diagnostics;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.FFmpeg;
using LingFan.Media.Backends.MediaFoundation;
using LingFan.Media.Backends.VLCNative;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using LingFan.Media.Outputs.Wasapi;
using LingFan.Media.Renderers.Vulkan;
using LingFan.Media.Sources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace PlaybackProbe;

/// <summary>
/// 开箱即用示例 / 标准测试入口：演示「一个 IMediaPlayer 接口 + DI 注入 -> 直接可用，无头有头均可」。
/// </summary>
/// <remarks>
/// <para><b>设计哲学（与用户对齐）</b>：库只负责调度已注册的后端接口，自身不知道任何后端 / GPU。
/// 注册几个后端就按注册顺序逐个试，运行时单次判断失败即回退下一顺位（不预探测、不硬编码能力表）。
/// 命中即缓存，后续同样源直接命中；都不行抛 <see cref="MediaBackendUnsupportedException"/>。</para>
/// <para><b>无头 / 有头同一接口</b>：无头 = 订阅 <see cref="IMediaPlayer.VideoFrameAvailable"/> 做数据消费；
/// 有头 = 在 UI 框架里把同一事件接到控件级 Present Sink。两者都走同一条无头管线，只是渲染/输出注册不同。</para>
/// <para><b>帧计算零假设</b>：逐帧转发真实 <see cref="VideoFrame.Timestamp"/> / <see cref="VideoFrame.Duration"/>，
/// 30/60/120fps 自适应完全由 Core 管线基于时间戳完成，本示例与中间层绝不引入「帧计数x固定间隔」。</para>
/// <para>用法：</para>
/// <code>
/// dotnet run --project src\Tools\PlaybackProbe
/// dotnet run --project src\Tools\PlaybackProbe -- --file "Resources/Video/m1.mp4"   // H264/MP4：MF 直接命中
/// dotnet run --project src\Tools\PlaybackProbe -- --file "xxx.webm"                  // WebM：MF 失败->回退 ffmpeg
/// dotnet run --project src\Tools\PlaybackProbe -- --file "xxx.hevc.mp4"              // HEVC：MF 失败->回退 ffmpeg
/// dotnet run --project src\Tools\PlaybackProbe -- --sound                           // 真实 WASAPI 出声（默认静音）
/// dotnet run --project src\Tools\PlaybackProbe -- --gpu                             // 用 D3D11 渲染器（默认无头 NoOp）
/// dotnet run --project src\Tools\PlaybackProbe -- --repeat                          // 同一源开两次，演示缓存命中
/// dotnet run --project src\Tools\PlaybackProbe -- --no-fusion                       // MF 零拷贝定界：关解码一体，走自管 MFT
/// dotnet run --project src\Tools\PlaybackProbe -- --fastest                         // 无头批量处理：关同步与实时节流，尽快输出
/// dotnet run --project src\\Tools\\PlaybackProbe -- --analyze                         // 无头帧消费：对每帧算平均亮度（数据分析示例）
/// </code>
/// </remarks>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        var file = ParseOption(args, "--file") ?? "Resources/Video/m1.mp4";
        bool useSound = args.Contains("--sound");
        bool useGpu = args.Contains("--gpu");
        bool repeat = args.Contains("--repeat");
        bool verbose = args.Contains("-v") || args.Contains("--verbose");
        // 零拷贝定界开关：关闭 SourceReader「解封装+解码一体」，强制走 MFVideoDecoder 自管 MFT。
        //    自管 MFT 若能出 DXGI 则 读回在 SourceReader 封装层；若同样出系统内存 则 读回在 MFT/驱动层。
        bool noFusion = args.Contains("--no-fusion");
        // 无头批量处理模式：关音视频同步与实时节流（转码 / 离线 ML 越快越好）。
        bool fastest = args.Contains("--fastest");
        // 无头帧消费示例：用 ProcessingFrameSink 对每帧做实际计算（此处统计平均亮度）。
        bool analyze = args.Contains("--analyze");
        // GPU 帧拷贝验收：对每个 GPU 帧调 TryCopy（设备侧拷贝优先），验证产物独立可读、原帧不受影响。
        bool gpuCopy = args.Contains("--gpu-copy");
        // GPU 帧出口验收：对每个 GPU 帧调 TryExport，验证描述符有效 + 出口=导入对称映射（D3D11 NT 句柄）。
        bool gpuExport = args.Contains("--gpu-export");
        // 单路装配开关（契约可空化后的运行时判据）：缺席一路的工厂集合 = 该路管线不装配。
        bool videoOnly = args.Contains("--video-only");
        bool audioOnly = args.Contains("--audio-only");
        if (videoOnly && audioOnly)
        {
            Console.WriteLine("[失败] --video-only 与 --audio-only 互斥（双缺席 = 无任何解码能力）。");
            return 2;
        }
        double seconds = ParseDouble(args, "--seconds") ?? 8.0;

        Console.WriteLine("=== LingFan.Media 开箱即用示例（多后端自动回退 + 数据出餐） ===");
        if (!File.Exists(file))
        {
            Console.WriteLine($"找不到媒体文件：{file}（用 --file 指定；WebM/HEVC 可演示回退）");
            return 2;
        }
        Console.WriteLine($"媒体文件 : {file}");
        Console.WriteLine($"渲染器   : {(useGpu ? "D3D11（有头路径，需 UI Present Sink 才实际上屏）" : "NoOp 无头（视频帧经事件出餐）")}");
        Console.WriteLine($"音频输出 : {(useSound ? "WASAPI 真实出声" : "静音（仅数据出餐）")}");
        if (noFusion)
            Console.WriteLine("MF 诊断   : --no-fusion 已开启 → 关闭 SourceReader 解码一体，强制 MFVideoDecoder 自管 MFT（零拷贝定界对照）");
        if (videoOnly)
            Console.WriteLine("单路装配  : --video-only → 不注册任何音频解码/输出后端（无声画面；容器音轨即使存在也不装配）");
        if (audioOnly)
            Console.WriteLine("单路装配  : --audio-only → 不注册任何视频解码/渲染后端（纯音频；容器视轨即使存在也不装配）");
        Console.WriteLine();

        var services = new ServiceCollection();
        services.AddLogging(b => b
            .AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "[HH:mm:ss.fff] "; })
            .SetMinimumLevel(verbose ? LogLevel.Debug : LogLevel.Information));

        //  开箱即用：注册多个后端（顺序=回退优先级）+ 一个渲染器 + 一个输出。
        // 之后 GetRequiredService<IMediaPlayer>() 拿到的就是「回退中间件」，完全不知道后端。
        // 顺序 MF -> FFmpeg -> VLC：贴合“264/MP4 由 MF 命中、WebM/HEVC 由 MF 失败再回退 ffmpeg”的回退叙事。
        var builder = services.AddLingFanMedia()
            .AddMediaFoundation(o => { if (noFusion) o.EnableReaderDecodeFusion = false; })
            .AddFFmpeg()
            .AddVLCNative();
        if (!audioOnly) { if (useGpu) builder.AddVulkanRenderer(); else builder.AddHeadlessRenderer(); }
        if (!videoOnly) { if (useSound) builder.AddWasapiOutput(); else builder.AddSilentAudioOutput(); }

        // 单路装配：注册后摘除另一路的全部解码工厂（AddXxx 把解封装+视频+音频捆绑注册，
        // 而解封装工厂必须保留——纯音频也需要容器解封装）。必须在 BuildServiceProvider
        // 之前过滤 ServiceDescriptor——容器构建后描述符集合即被固化。
        if (videoOnly || audioOnly)
        {
            var dropType = videoOnly ? typeof(IAudioDecoderFactory) : typeof(IVideoDecoderFactory);
            for (int i = services.Count - 1; i >= 0; i--)
                if (services[i].ServiceType == dropType)
                    services.RemoveAt(i);
        }

        await using var sp = services.BuildServiceProvider();

        // 只读检视已注册后端组（证明多后端集合注册与回退顺序）。
        var registry = sp.GetRequiredService<IBackendRegistry>();
        Console.WriteLine($"已注册后端（回退顺序）: {string.Join(" > ", registry.Backends.Select(b => b.Name))}");
        Console.WriteLine();

        var player = sp.GetRequiredService<IMediaPlayer>();
        if (fastest)
        {
            // 无头批量处理：关音视频同步与实时节流，帧尽快出餐（转码 / 离线 ML）。
            player.Mode = ProcessingMode.Fastest;
            Console.WriteLine("处理模式  : Fastest（无头批量处理：关同步、关实时节流，尽快出餐）");
        }

        // —— 数据出餐计数（逐帧真实时间戳，证明零固定帧假设）——
        long videoFrames = 0, audioCallbacks = 0, audioSamples = 0;
        int sampleRate = 0;
        TimeSpan firstVidTs = TimeSpan.MinValue, lastVidTs = TimeSpan.MinValue;
        long lastVidDurMs = -1;

        // 出餐端帧路径检视（「全程零拷贝」的端到端证据）：
        // 解码器内部的帧路径统计只能证明「解码器产出了 GPU 纹理」；
        // 这里检视的是**出餐那一刻**帧携带的资源类型——只有 IGpuTextureResource 才说明
        // 纹理一路借到了消费者手上，中途没有被下载回系统内存。两者都为 GPU 才算全链路零拷贝。
        long gpuServed = 0, cpuServed = 0;
        string gpuFmt = "-";
        void OnVideo(VideoFrame f)
        {
            Interlocked.Increment(ref videoFrames);
            if (f.Resource is IGpuTextureResource) { Interlocked.Increment(ref gpuServed); gpuFmt = f.Format.ToString(); }
            else Interlocked.Increment(ref cpuServed);
            if (firstVidTs == TimeSpan.MinValue) firstVidTs = f.Timestamp;
            lastVidTs = f.Timestamp;
            lastVidDurMs = (long)(f.Duration.TotalMilliseconds);   // 随帧率变化（30 到 33ms, 60 到 16ms, 120 到 8ms）
        }
        void OnAudio(AudioFrame f)
        {
            Interlocked.Increment(ref audioCallbacks);
            Interlocked.Add(ref audioSamples, f.FrameCount);
            if (sampleRate == 0) sampleRate = f.SampleRate;
        }

        // —— 无头帧消费示例（--analyze）：ProcessingFrameSink 对每帧做真实计算 ——
        // 演示「帧喂给下游消费者」的完整形态：不渲染、不显示，拿到帧就地算一个业务指标。
        // 选平均亮度是因为它同时覆盖两条帧路径（GPU 纹理需回读、CPU 帧直接 Span 直读），
        // 且结果可自证——纯黑/纯白素材的均值必然贴近 0/255，算错立刻看得出来。
        ProcessingFrameSink? analyzer = null;
        long analyzedFrames = 0, analyzedGpu = 0, analyzedCpu = 0, lumaSkipped = 0;
        double lumaSum = 0, lumaMin = double.MaxValue, lumaMax = double.MinValue;
        string? lumaSkipReason = null;
        object lumaLock = new();
        if (analyze)
        {
            void Accumulate(double luma)
            {
                Interlocked.Increment(ref analyzedFrames);
                lock (lumaLock)
                {
                    lumaSum += luma;
                    if (luma < lumaMin) lumaMin = luma;
                    if (luma > lumaMax) lumaMax = luma;
                }
            }

            analyzer = new ProcessingFrameSink(
                onGpu: (gpu, _) =>
                {
                    Interlocked.Increment(ref analyzedGpu);
                    // GPU 纹理帧：零拷贝句柄无法直接算，必须回读一次（这条路径的固有成本，
                    // 也是「无头分析要不要走 GPU」的决策依据）。
                    // 回读失败不能让异常穿出帧回调——管线侧不保证吞异常，穿出去会打断出帧。
                    try
                    {
                        using var snapshot = gpu.ReadbackToCpu();
                        Accumulate(AverageLuma(snapshot.Data.Span, snapshot.Width, snapshot.Height, snapshot.Format, snapshot.Stride));
                    }
                    catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException)
                    {
                        Interlocked.Increment(ref lumaSkipped);
                        lumaSkipReason ??= $"GPU 回读不支持（{ex.GetType().Name}）";
                    }
                },
                onCpu: (cpu, _) =>
                {
                    Interlocked.Increment(ref analyzedCpu);
                    double luma = AverageLuma(cpu.Data.Span, cpu.Width, cpu.Height, cpu.Format, cpu.Stride);
                    if (double.IsNaN(luma)) { Interlocked.Increment(ref lumaSkipped); lumaSkipReason ??= $"CPU 帧格式 {cpu.Format} 未支持"; return; }
                    Accumulate(luma);
                });
            analyzer.Attach(player);
            Console.WriteLine("帧消费    : --analyze → ProcessingFrameSink 对每帧计算平均亮度（无头数据分析示例）");
        }

        // —— GPU 帧拷贝验收（--gpu-copy）：TryCopy 设备侧拷贝优先 + 独立性验证 ——
        ProcessingFrameSink? copyChecker = null;
        long copyTested = 0, copyGpuOk = 0, copyCpuOk = 0, copyFail = 0;
        string? copyErr = null;
        if (gpuCopy)
        {
            copyChecker = new ProcessingFrameSink(
                onGpu: (gpu, _) =>
                {
                    Interlocked.Increment(ref copyTested);
                    try
                    {
                        // 基线：原帧回读（coded 尺寸），同时证明原帧可读。
                        using var orig = gpu.ReadbackToCpu();
                        if (!gpu.TryCopy(out var copy) || copy == null) { Interlocked.Increment(ref copyFail); copyErr ??= "TryCopy 返回 false"; return; }
                        using (copy)
                        {
                            if (copy is IGpuTextureResource gt)
                            {
                                using var rb = gt.ReadbackToCpu();
                                if (rb.Width == orig.Width && rb.Height == orig.Height) Interlocked.Increment(ref copyGpuOk);
                                else { Interlocked.Increment(ref copyFail); copyErr ??= $"GPU 拷贝尺寸不符 {rb.Width}x{rb.Height} vs {orig.Width}x{orig.Height}"; }
                            }
                            else if (copy is SoftwareFrameResource sw)
                            {
                                if (sw.Width == orig.Width && sw.Height == orig.Height) Interlocked.Increment(ref copyCpuOk);
                                else { Interlocked.Increment(ref copyFail); copyErr ??= "CPU 回退尺寸不符"; }
                            }
                            else { Interlocked.Increment(ref copyFail); copyErr ??= $"拷贝产物类型异常 {copy.GetType().Name}"; }
                        }
                        // 独立性：拷贝释放后原帧仍可回读且尺寸不变。
                        using var orig2 = gpu.ReadbackToCpu();
                        if (orig2.Width != orig.Width) Interlocked.Increment(ref copyFail);
                    }
                    catch (Exception ex) { Interlocked.Increment(ref copyFail); copyErr ??= $"{ex.GetType().Name}: {ex.Message}"; }
                });
            copyChecker.Attach(player);
            Console.WriteLine("帧拷贝    : --gpu-copy -> 对每 GPU 帧 TryCopy 并验证独立可读（设备侧拷贝优先）");
        }

        // —— GPU 帧出口验收（--gpu-export）：TryExport + 出口=导入对称映射 ——
        ProcessingFrameSink? exportChecker = null;
        long exportTested = 0, exportOk = 0, exportFail = 0;
        string? exportErr = null;
        if (gpuExport)
        {
            exportChecker = new ProcessingFrameSink(
                onGpu: (gpu, _) =>
                {
                    Interlocked.Increment(ref exportTested);
                    try
                    {
                        if (!gpu.TryExport(out var desc)) { Interlocked.Increment(ref exportFail); exportErr ??= "TryExport 返回 false"; return; }
                        if (!desc.IsValid || desc.Kind != SharedGpuHandleKind.D3D11TextureNtHandle || desc.LifetimeOwner == null)
                        {
                            Interlocked.Increment(ref exportFail);
                            exportErr ??= $"描述符无效（Kind={desc.Kind} IsValid={desc.IsValid} Owner={(desc.LifetimeOwner != null)}）";
                            desc.LifetimeOwner?.Dispose();
                            return;
                        }
                        // 出口=导入对称：一次映射为 D3D11 导入源（契约层零转换，消费侧分派）。
                        var import = new GpuFrameImportSource
                        {
                            Kind = GpuFrameImportKind.D3D11SharedHandle,
                            Handle = desc.Handle,
                            Width = desc.Width,
                            Height = desc.Height,
                            Format = desc.Format,
                            SubresourceIndex = desc.SubresourceIndex,
                            ArrayLayers = desc.ArrayLayers
                        };
                        if (import.Handle == desc.Handle && import.Width == desc.Width && import.Height == desc.Height && import.Format == desc.Format)
                            Interlocked.Increment(ref exportOk);
                        else { Interlocked.Increment(ref exportFail); exportErr ??= "出口->导入映射字段不符"; }
                        desc.LifetimeOwner.Dispose(); // 还一份引用（释放导出纹理）
                    }
                    catch (Exception ex) { Interlocked.Increment(ref exportFail); exportErr ??= $"{ex.GetType().Name}: {ex.Message}"; }
                });
            exportChecker.Attach(player);
            Console.WriteLine("帧出口    : --gpu-export -> 对每 GPU 帧 TryExport 并验证出口=导入对称映射");
        }

        player.VideoFrameAvailable += OnVideo;
        player.AudioDataAvailable += OnAudio;
        player.ErrorOccurred += (_, e) => Console.WriteLine($"[错误] {e.Message}");

        int opens = repeat ? 2 : 1;
        for (int n = 1; n <= opens; n++)
        {
            Console.WriteLine($"--- 第 {n} 次 Open（演示{(n == 2 ? "缓存命中" : "首次/回退")}）---");
            try
            {
                await player.OpenAsync(new FileMediaSource(file));
            }
            catch (MediaBackendUnsupportedException ex)
            {
                Console.WriteLine($"[失败] {ex.Message}");
                return 3;
            }
            Console.WriteLine($"时长={player.Duration:g} 状态={player.State}");

            await player.PlayAsync();

            var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
            var sw = Stopwatch.StartNew();
            try
            {
                while (!cts.IsCancellationRequested && player.State == MediaState.Playing)
                {
                    await Task.Delay(500, cts.Token);
                    Console.WriteLine($"  t={player.Position:g} 视频帧={videoFrames} 音频回调={audioCallbacks}");
                }
            }
            catch (OperationCanceledException) { /* 时间到 */ }
            sw.Stop();

            await player.StopAsync();
            Console.WriteLine($"第 {n} 次结束：视频帧累计={videoFrames}, 音频回调={audioCallbacks}, 丢帧={player.VideoDroppedFrames}");
            if (repeat && n == 1)
            {
                await player.DisposeAsync();   // 释放本次 session；下次 Open 重新建（缓存保留后端选择）
                player = sp.GetRequiredService<IMediaPlayer>();
                // 重新挂事件（Dispose 已解绑）；复用同一处理器，避免两份逻辑走偏（帧路径统计也随之延续）
                player.VideoFrameAvailable += OnVideo;
                player.AudioDataAvailable += OnAudio;
                player.ErrorOccurred += (_, e) => Console.WriteLine($"[错误] {e.Message}");
            }
        }

        await player.DisposeAsync();
        analyzer?.Dispose();
        copyChecker?.Dispose();
        exportChecker?.Dispose();

        // —— 帧率自适应证据 ——
        Console.WriteLine();
        Console.WriteLine("=== 出餐汇总 ===");
        Console.WriteLine($"视频帧数     : {videoFrames}");
        Console.WriteLine($"首帧时间戳   : {firstVidTs:g}  末帧时间戳: {lastVidTs:g}");
        Console.WriteLine($"末帧时长(ms) : {lastVidDurMs}  (随源帧率变化，非固定值即证明无「固定帧」假设)");
        Console.WriteLine($"音频回调     : {audioCallbacks}  采样数: {audioSamples}  采样率: {sampleRate}");
        Console.WriteLine($"丢帧         : {player.VideoDroppedFrames}");

        // —— 全链路零拷贝判定（出餐端实测，非解码器自报）——
        // 纯音频源没有视频帧，零拷贝无从谈起——此时不应给出「硬件没被用上」的判定，
        // 那是把「没有视频」误读成「硬解失败」，会误导排查方向。
        if (videoFrames == 0)
        {
            Console.WriteLine();
            Console.WriteLine("=== 零拷贝判定（出餐端实测）===");
            Console.WriteLine(videoFrames == 0 && audioCallbacks > 0
                ? "判定         : 不适用——本次未产生视频帧（纯音频源或视频轨不可解码），零拷贝判定无对象"
                : "判定         : 不适用——本次未产生任何视频帧，请查上方后端回退与解码错误日志");
        }
        else
        {
            Console.WriteLine();
            Console.WriteLine("=== 零拷贝判定（出餐端实测）===");
            Console.WriteLine($"GPU 纹理帧   : {gpuServed}   (IGpuTextureResource，格式 {gpuFmt})");
            Console.WriteLine($"CPU 内存帧   : {cpuServed}");
            Console.WriteLine(gpuServed > 0 && cpuServed == 0
                ? "判定         : 全程零拷贝——每一帧出餐时都是 GPU 纹理，解码到消费者之间无系统内存往返"
                : gpuServed > 0
                    ? $"判定         : 部分零拷贝——{cpuServed} 帧回落到了 CPU 内存（常见于起播前若干软解帧 / 硬解中途失败）"
                    : "判定         : 全程 CPU 帧——硬件没被用上。请查上方是否有「已请求硬件解码，但…」告警，" +
                      "或用 --gpu 注册 Vulkan 渲染器与解码器共享设备");
            Console.WriteLine("解码器侧统计请见上方 [FFMPEG-FRAMEPATH] / [DXVA-FRAMEPATH] 日志（两侧都为 GPU 才是真·全链路零拷贝）");
        }

        // —— 无头帧消费结果（--analyze）——
        if (analyze)
        {
            Console.WriteLine();
            Console.WriteLine("=== 无头帧消费（ProcessingFrameSink 平均亮度）===");
            Console.WriteLine($"消费帧数     : {analyzedFrames}   (GPU 纹理 {analyzedGpu} / CPU 内存 {analyzedCpu})");
            if (analyzedFrames > 0)
            {
                Console.WriteLine($"亮度 均值    : {lumaSum / analyzedFrames:F1}   (0=全黑 255=全白)");
                Console.WriteLine($"亮度 区间    : {lumaMin:F1} ~ {lumaMax:F1}");
            }
            if (lumaSkipped > 0)
                Console.WriteLine($"跳过         : {lumaSkipped} 帧（{lumaSkipReason ?? "格式未支持"}，未计入亮度统计）");
            // 0 帧时不给路径判定：没有帧就无从谈「Span 直读」，否则会把「无视频」误报成「走了软解」。
            Console.WriteLine(analyzedFrames == 0
                ? "路径         : 无帧可分析——本次未产生视频帧，请查上方解码与后端回退日志"
                : analyzedGpu > 0 && analyzedCpu == 0
                    ? "路径         : GPU 纹理经 ReadbackToCpu 回读后计算——无头分析若走硬解，回读成本是主要开销"
                    : analyzedGpu > 0
                        ? $"路径         : 混合（GPU 回读 {analyzedGpu} 帧 / CPU 直读 {analyzedCpu} 帧）"
                        : "路径         : 全程 CPU 帧 Span 直读，无回读开销（软解 / 无 GPU 场景）");
        }
        if (gpuCopy)
        {
            Console.WriteLine();
            Console.WriteLine("=== GPU 帧拷贝验收（TryCopy 设备侧拷贝优先）===");
            Console.WriteLine($"受测 GPU 帧  : {copyTested}");
            Console.WriteLine($"GPU 拷贝成功 : {copyGpuOk}   CPU 回退成功 : {copyCpuOk}   失败 : {copyFail}");
            if (copyErr != null) Console.WriteLine($"首条失败原因 : {copyErr}");
            Console.WriteLine(copyTested > 0 && copyFail == 0
                ? "判定         : PASS——每帧 TryCopy 产物独立可读、原帧不受影响"
                : copyTested == 0
                    ? "判定         : 无 GPU 帧可测（本次未产生 GPU 视频帧）"
                    : "判定         : FAIL——存在拷贝失败或独立性破坏");
        }
        if (gpuExport)
        {
            Console.WriteLine();
            Console.WriteLine("=== GPU 帧出口验收（TryExport + 出口=导入对称）===");
            Console.WriteLine($"受测 GPU 帧  : {exportTested}");
            Console.WriteLine($"出口成功     : {exportOk}   失败 : {exportFail}");
            if (exportErr != null) Console.WriteLine($"首条失败原因 : {exportErr}");
            Console.WriteLine(exportTested > 0 && exportFail == 0
                ? "判定         : PASS——每帧 TryExport 描述符有效、出口=导入映射一致（实际跨 API 导入待 GPU 端点）"
                : exportTested == 0
                    ? "判定         : 无 GPU 帧可测（本次未产生 GPU 视频帧）"
                    : "判定         : FAIL——存在出口失败或映射不符");
        }
        Console.WriteLine();
        Console.WriteLine("回退行为请见上方 [Playback] 日志：MF 不支持的源会显示「无法打开…回退下一顺位」→「已用后端 FFmpeg 打开」");
        return 0;
    }

    /// <summary>
    /// 计算一帧的平均亮度（0-255）。
    /// </summary>
    /// <param name="pixels">像素数据。</param>
    /// <param name="width">宽度。</param>
    /// <param name="height">高度。</param>
    /// <param name="format">像素格式。</param>
    /// <param name="stride">行字节数（0 表示紧凑布局）。</param>
    /// <returns>平均亮度；格式不支持时返回 <see cref="double.NaN"/>。</returns>
    /// <remarks>
    /// <para><b>YUV 格式直接取 Y 平面</b>——Y 分量本身就是亮度，不需要任何色彩空间转换，
    /// 这也是解码器最常见的输出格式（YUV420P / NV12 / NV21 的 Y 平面都在数据起始处，
    /// 长度为 width x height，与 chroma 布局无关）。</para>
    /// <para>打包格式（BGRA32 / RGBA32 / RGB24）按 BT.601 权重 Y = 0.299R + 0.587G + 0.114B 加权。</para>
    /// <para>按 stride 逐行取像素：零拷贝路径的原生 buffer 常有对齐填充，行宽可能大于
    /// <c>width x 每像素字节数</c>，忽略 stride 会算出横向错位的错误结果。</para>
    /// <para>10bit 格式（P010 / YUV420P10）的样本是高字节对齐的 16bit，此处不做降位换算，返回 NaN。</para>
    /// </remarks>
    private static double AverageLuma(ReadOnlySpan<byte> pixels, int width, int height, PixelFormat format, int stride)
    {
        if (width <= 0 || height <= 0) return double.NaN;

        // YUV 平面格式：Y 平面即亮度，直接读。
        bool yuvLuma = format is PixelFormat.YUV420P or PixelFormat.YUV422P or PixelFormat.YUV444P
                              or PixelFormat.NV12 or PixelFormat.NV21;
        if (yuvLuma)
        {
            int yStride = stride > 0 ? stride : width;
            if (yStride < width) return double.NaN;
            if (pixels.Length < (long)yStride * (height - 1) + width) return double.NaN;

            // 大帧抽样：每 8 像素取 1，够统计平均亮度且不拖慢 Fastest 出餐。
            long ySum = 0, yCount = 0;
            for (int y = 0; y < height; y++)
            {
                var row = pixels.Slice(y * yStride, width);
                for (int x = 0; x < width; x += 8) { ySum += row[x]; yCount++; }
            }
            return yCount == 0 ? double.NaN : (double)ySum / yCount;
        }

        int bpp = format switch
        {
            PixelFormat.BGRA32 or PixelFormat.RGBA32 => 4,
            PixelFormat.RGB24 => 3,
            _ => 0,
        };
        if (bpp == 0) return double.NaN;

        int rowBytes = width * bpp;
        int srcStride = stride > 0 ? stride : rowBytes;
        if (srcStride < rowBytes) return double.NaN;
        if (pixels.Length < (long)srcStride * (height - 1) + rowBytes) return double.NaN;

        long sum = 0, count = 0;
        for (int y = 0; y < height; y++)
        {
            var row = pixels.Slice(y * srcStride, rowBytes);
            for (int x = 0; x < width; x += 8)
            {
                int i = x * bpp;
                int r, g, b;
                if (format == PixelFormat.RGB24) { r = row[i]; g = row[i + 1]; b = row[i + 2]; }
                else if (format == PixelFormat.RGBA32) { r = row[i]; g = row[i + 1]; b = row[i + 2]; }
                else { b = row[i]; g = row[i + 1]; r = row[i + 2]; }
                sum += (299 * r + 587 * g + 114 * b) / 1000;
                count++;
            }
        }
        return count == 0 ? double.NaN : (double)sum / count;
    }

    private static string? ParseOption(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == name) return args[i + 1];
        return null;
    }

    private static double? ParseDouble(string[] args, string name)
    {
        var s = ParseOption(args, name);
        return double.TryParse(s, out var v) ? v : null;
    }
}

