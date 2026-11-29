namespace Mp4DemuxProbe;

/// <summary>
/// 自研 MP4 解封装探针入口：离线判据（合成真值 + fail-closed）恒跑；
/// <c>--file &lt;路径&gt;</c> 追加真实文件解析与逐包读取判据；
/// <c>--reconcile &lt;路径&gt;</c> 追加与 FFmpegDemuxer 的逐包对账（加载 FFmpeg 作真值）。
/// </summary>
/// <remarks>
/// 离线判据纯托管零原生依赖；对账路径显式 opt-in，不影响纯度断言口径。
/// </remarks>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        var (pass, fail) = await OfflineCases.RunAsync();

        int fileIdx = Array.IndexOf(args, "--file");
        if (fileIdx >= 0 && fileIdx + 1 < args.Length)
        {
            var (fp, ff) = await RealFileCases.RunAsync(args[fileIdx + 1]);
            pass += fp; fail += ff;
        }

        int recIdx = Array.IndexOf(args, "--reconcile");
        if (recIdx >= 0 && recIdx + 1 < args.Length)
        {
            var (rp, rf) = await ReconcileCases.RunAsync(args[recIdx + 1]);
            pass += rp; fail += rf;
        }

        int rejIdx = Array.IndexOf(args, "--expect-reject");
        if (rejIdx >= 0 && rejIdx + 1 < args.Length)
        {
            // 坏箱判据：自研解析必须显式拒绝（NotSupportedException），不得假绿打开。
            bool rejected = false;
            string detail = "";
            try
            {
                var fs = new FileStream(args[rejIdx + 1], FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, true);
                var adapter = new FileStreamAdapter(fs);
                var d = new LingFan.Media.Formats.MP4.Demuxer.MP4Demuxer(
                    Microsoft.Extensions.Logging.Abstractions.NullLogger<LingFan.Media.Formats.MP4.Demuxer.MP4Demuxer>.Instance);
                try { await d.OpenAsync(adapter); }
                finally { await d.DisposeAsync(); adapter.Close(); await fs.DisposeAsync(); }
                detail = "未拒绝（假绿）";
            }
            catch (NotSupportedException ex)
            {
                rejected = true;
                detail = ex.Message;
            }
            if (rejected) { pass++; Console.WriteLine($"[PASS] 坏箱显式拒绝: {detail}"); }
            else { fail++; Console.WriteLine($"[FAIL] 坏箱显式拒绝: {detail}"); }
        }

        Console.WriteLine($"[MP4-DEMUX] pass={pass} fail={fail}");
        Console.WriteLine(fail == 0 ? "总体 PASS" : "总体 FAIL");
        return fail == 0 ? 0 : 1;
    }
}