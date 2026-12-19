using LingFan.Media.Abstractions;

namespace PlaybackProbe;

/// <summary>
/// 汇总报告：帧率自适应证据、全链路零拷贝判定、以及各验收开关的结论。
/// </summary>
/// <remarks>
/// <para>判定文案区分「没产生帧」与「帧走了 CPU」——前者是无对象可判，
/// 后者才是硬件没被用上。把两者混为一谈会误导排查方向。</para>
/// <para>零拷贝的判据取自消费端（消费者拿到的帧类型），而不是解码器自报：
/// 解码器说「产出了 GPU 纹理」只证明它自己那一层，中途是否被下载回系统内存要看出口。</para>
/// </remarks>
internal static partial class Program
{
    private static void PrintReport(ProbeSinks sinks, ProbeRun run)
    {
        Console.WriteLine();
        Console.WriteLine("=== 输出汇总 ===");
        Console.WriteLine($"视频帧数     : {sinks.VideoFrames}");
        Console.WriteLine($"首帧时间戳   : {sinks.FirstVideoTimestamp:g}  末帧时间戳: {sinks.LastVideoTimestamp:g}");
        Console.WriteLine($"末帧时长(ms) : {sinks.LastVideoDurationMs}  (随源帧率变化，非固定值即证明无「固定帧」假设)");
        Console.WriteLine($"音频回调     : {sinks.AudioCallbacks}  采样数: {sinks.AudioSamples}  采样率: {sinks.SampleRate}");
        Console.WriteLine($"丢帧         : {run.DroppedFrames}");

        PrintZeroCopyVerdict(sinks);
        PrintLumaReport(sinks);
        PrintCopyReport(sinks);
        PrintExportReport(sinks);
        PrintRetainReport(sinks);

        Console.WriteLine();
        Console.WriteLine("回退行为请见上方 [Playback] 日志：MF 不支持的源会显示「无法打开…回退下一顺位」→「已用后端 FFmpeg 打开」");
    }

    private static void PrintZeroCopyVerdict(ProbeSinks sinks)
    {
        Console.WriteLine();
        Console.WriteLine("=== 零拷贝判定（消费端实测）===");

        // 纯音频源没有视频帧，零拷贝无从谈起——此时不应给出「硬件没被用上」的判定，
        // 那是把「没有视频」误读成「硬解失败」，会误导排查方向。
        if (sinks.VideoFrames == 0)
        {
            Console.WriteLine(sinks.AudioCallbacks > 0
                ? "判定         : 不适用——本次未产生视频帧（纯音频源或视频轨不可解码），零拷贝判定无对象"
                : "判定         : 不适用——本次未产生任何视频帧，请查上方后端回退与解码错误日志");
            return;
        }

        var (gpu, cpu) = sinks.ServedFrames;
        Console.WriteLine($"GPU 纹理帧   : {gpu}   (IGpuTextureResource，格式 {sinks.GpuFormat})");
        Console.WriteLine($"CPU 内存帧   : {cpu}");
        Console.WriteLine(gpu > 0 && cpu == 0
            ? "判定         : 全程零拷贝——每一帧输出时都是 GPU 纹理，解码到消费者之间无系统内存往返"
            : gpu > 0
                ? $"判定         : 部分零拷贝——{cpu} 帧回落到了 CPU 内存（常见于起播前若干软解帧 / 硬解中途失败）"
                : "判定         : 全程 CPU 帧——硬件没被用上。请查上方是否有「已请求硬件解码，但…」告警，" +
                  "或用 --gpu 注册 Vulkan 渲染器与解码器共享设备");
        Console.WriteLine("解码器侧统计请见上方 [FFMPEG-FRAMEPATH] / [DXVA-FRAMEPATH] 日志（两侧都为 GPU 才是真·全链路零拷贝）");
    }

    private static void PrintLumaReport(ProbeSinks sinks)
    {
        if (sinks.Luma.Frames == 0 && sinks.Luma.Skipped == 0) return;

        var (frames, gpu, cpu, skipped, mean, min, max) = sinks.Luma;
        Console.WriteLine();
        Console.WriteLine("=== 无头帧消费（ProcessingFrameSink 平均亮度）===");
        Console.WriteLine($"消费帧数     : {frames}   (GPU 纹理 {gpu} / CPU 内存 {cpu})");
        if (frames > 0)
        {
            Console.WriteLine($"亮度 均值    : {mean:F1}   (0=全黑 255=全白)");
            Console.WriteLine($"亮度 区间    : {min:F1} ~ {max:F1}");
        }
        if (skipped > 0)
            Console.WriteLine($"跳过         : {skipped} 帧（{sinks.LumaSkipReason ?? "格式未支持"}，未计入亮度统计）");

        // 0 帧时不给路径判定：没有帧就无从谈「Span 直读」，否则会把「无视频」误报成「走了软解」。
        Console.WriteLine(frames == 0
            ? "路径         : 无帧可分析——本次未产生视频帧，请查上方解码与后端回退日志"
            : gpu > 0 && cpu == 0
                ? "路径         : GPU 纹理经 ReadbackToCpu 回读后计算——无头分析若走硬解，回读成本是主要开销"
                : gpu > 0
                    ? $"路径         : 混合（GPU 回读 {gpu} 帧 / CPU 直读 {cpu} 帧）"
                    : "路径         : 全程 CPU 帧 Span 直读，无回读开销（软解 / 无 GPU 场景）");
    }

    private static void PrintCopyReport(ProbeSinks sinks)
    {
        if (sinks.Copy.Tested == 0 && sinks.Copy.Fail == 0) return;

        var (tested, gpuOk, cpuOk, fail) = sinks.Copy;
        Console.WriteLine();
        Console.WriteLine("=== GPU 帧拷贝验收（TryCopy 设备侧拷贝优先）===");
        Console.WriteLine($"受测 GPU 帧  : {tested}");
        Console.WriteLine($"GPU 拷贝成功 : {gpuOk}   CPU 回退成功 : {cpuOk}   失败 : {fail}");
        if (sinks.CopyError != null) Console.WriteLine($"首条失败原因 : {sinks.CopyError}");
        Console.WriteLine(tested > 0 && fail == 0
            ? "判定         : PASS——每帧 TryCopy 产物独立可读、原帧不受影响"
            : tested == 0
                ? "判定         : 无 GPU 帧可测（本次未产生 GPU 视频帧）"
                : "判定         : FAIL——存在拷贝失败或独立性破坏");
    }

    private static void PrintExportReport(ProbeSinks sinks)
    {
        if (sinks.Export.Tested == 0 && sinks.Export.Fail == 0) return;

        var (tested, ok, fail) = sinks.Export;
        Console.WriteLine();
        Console.WriteLine("=== GPU 帧出口验收（TryExport + 出口=导入对称）===");
        Console.WriteLine($"受测 GPU 帧  : {tested}");
        Console.WriteLine($"出口成功     : {ok}   失败 : {fail}");
        if (sinks.ExportError != null) Console.WriteLine($"首条失败原因 : {sinks.ExportError}");
        Console.WriteLine(tested > 0 && fail == 0
            ? "判定         : PASS——每帧 TryExport 描述符有效、出口=导入映射一致（实际跨 API 导入待 GPU 端点）"
            : tested == 0
                ? "判定         : 无 GPU 帧可测（本次未产生 GPU 视频帧）"
                : "判定         : FAIL——存在出口失败或映射不符");
    }

    private static void PrintRetainReport(ProbeSinks sinks)
    {
        GpuRetainChecker? checker = sinks.RetainChecker;
        if (checker is null) return;

        checker.Finish();   // 释放末尾克隆，保证引用对账闭合（只释放不回读）
        var (cloned, verified, released, fail) = checker.Counts;
        Console.WriteLine();
        Console.WriteLine("=== GPU 帧所有权验收（TryClone 跨回调零拷贝持有）===");
        Console.WriteLine($"克隆 GPU 帧  : {cloned}");
        Console.WriteLine($"跨回调校验   : {verified}   释放 : {released}   失败 : {fail}");
        if (checker.FirstError != null) Console.WriteLine($"首条失败原因 : {checker.FirstError}");
        bool leaked = cloned != released;
        // fail 优先：有 GPU 帧但 TryClone/校验失败时不得误报「无 GPU 帧可测」。
        string verdict = fail > 0
            ? $"判定         : FAIL——{fail} 帧所有权验收失败（{(leaked ? $"引用泄漏 克隆{cloned}≠释放{released}" : "不可共享/持有失效/校验失败")}）"
            : cloned == 0
                ? "判定         : 无 GPU 帧可测（本次未产生 GPU 视频帧）"
                : leaked
                    ? $"判定         : FAIL——引用泄漏（克隆 {cloned} ≠ 释放 {released}）"
                    : "判定         : PASS——GPU 帧可 Clone 跨回调零拷贝持有，句柄未变、像素有效，引用全部归还";
        Console.WriteLine(verdict);
    }
}
