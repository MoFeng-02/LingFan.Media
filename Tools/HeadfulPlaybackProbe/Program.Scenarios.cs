using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LingFan.Media.Abstractions;
using ProbeShared;

namespace HeadfulPlaybackProbe;

// Program 的场景编排段（部分类）：定时暂停/恢复调度 + 时间窗帧落盘。
// 用于复现「起播爆发 / 尾段循环 / 暂停恢复后停播」类时序问题：
// 帧落盘记录管线交付的真实画面，SCEN 日志记录传输操作瞬间的位置与供给量。
internal static partial class Program
{
    /// <summary>场景开关（命令行解析结果）。全部缺省时不改变探针原有行为。</summary>
    private sealed class ScenarioOptions
    {
        /// <summary>播放到该墙钟秒数时执行一次暂停（-1 = 不暂停）。</summary>
        public double PauseAt = -1;
        /// <summary>暂停后经过该秒数恢复播放。</summary>
        public double ResumeAfter = 2;
        /// <summary>起播连续落盘的帧数（0 = 不落盘）。</summary>
        public int DumpHead;
        /// <summary>时间窗落盘起点（墙钟秒，-1 = 关）。</summary>
        public double DumpAt = -1;
        /// <summary>时间窗落盘持续秒数。</summary>
        public double DumpFor;
        /// <summary>距媒体结尾该秒数内连续落盘（0 = 关），用于观察尾段是否重复交付。</summary>
        public double DumpTail;
        /// <summary>音频改用静默输出（NoOp 实时节流），复现无 WASAPI 的宿主装配。</summary>
        public bool SilentAudio;

        /// <summary>是否启用了任一场景开关。</summary>
        public bool Enabled => PauseAt >= 0 || DumpHead > 0 || DumpAt >= 0 || DumpTail > 0 || SilentAudio;

        /// <summary>从命令行解析场景开关。</summary>
        /// <param name="args">命令行参数。</param>
        /// <returns>场景选项。</returns>
        public static ScenarioOptions Parse(string[] args) => new()
        {
            PauseAt = ParseDouble(args, "--pause-at", -1),
            ResumeAfter = ParseDouble(args, "--resume-after", 2),
            DumpHead = (int)ParseDouble(args, "--dump-head", 0),
            DumpAt = ParseDouble(args, "--dump-at", -1),
            DumpFor = ParseDouble(args, "--dump-for", 0),
            DumpTail = ParseDouble(args, "--dump-tail", 0),
            SilentAudio = HasFlag(args, "--silent-audio"),
        };
    }

    /// <summary>场景运行状态（暂停调度进度 + 帧序号 + 独立墙钟）。</summary>
    private sealed class ScenarioState
    {
        /// <summary>场景墙钟（自订阅帧出口起计，约等于播放起点）。</summary>
        public readonly Stopwatch Wall = Stopwatch.StartNew();
        /// <summary>已执行暂停。</summary>
        public bool Paused;
        /// <summary>已执行恢复。</summary>
        public bool Resumed;
        /// <summary>第二轮暂停/恢复（验证多次暂停恢复的偏移累计）。</summary>
        public bool Paused2;
        /// <summary>第二轮恢复。</summary>
        public bool Resumed2;
        /// <summary>第二轮暂停墙钟。</summary>
        public double Pause2Wall;
        /// <summary>暂停发生时的场景墙钟秒数。</summary>
        public double PauseWall;
        /// <summary>帧出口交付序号（含未落盘帧）。</summary>
        public int FrameIndex;
    }

    /// <summary>
    /// 订阅帧出口并按三个窗口落盘：起播前 N 帧 / 指定时间窗 / 媒体尾段。
    /// 落盘在帧借用期内同步完成（FrameDumper 内部拷贝），不持有帧引用。
    /// 每帧同时打印 PTS 与墙钟，用于判别「短墙钟内交付大量帧」（爆发）与「PTS/画面重复」（循环）。
    /// </summary>
    /// <param name="player">播放器。</param>
    /// <param name="opt">场景选项。</param>
    /// <param name="saveDir">落盘根目录（按窗口分子目录 head/win/tail）。</param>
    /// <returns>场景状态（供暂停调度复用同一墙钟）。</returns>
    private static ScenarioState AttachScenarioDump(IMediaPlayer player, ScenarioOptions opt, string saveDir)
    {
        var st = new ScenarioState();
        player.VideoFrameAvailable += f =>
        {
            int n = Interlocked.Increment(ref st.FrameIndex);
            double t = st.Wall.Elapsed.TotalSeconds;
            bool head = opt.DumpHead > 0 && n <= opt.DumpHead;
            bool win = opt.DumpAt >= 0 && t >= opt.DumpAt && t <= opt.DumpAt + opt.DumpFor;
            bool tail = opt.DumpTail > 0 && player.Duration > TimeSpan.Zero
                        && player.Position >= player.Duration - TimeSpan.FromSeconds(opt.DumpTail);
            if (!head && !win && !tail)
                return;

            string tag = head ? "head" : win ? "win" : "tail";
            Console.WriteLine($"[SCEN-FRAME] {tag} n={n} pts={f.Timestamp.TotalSeconds:F4} wall={t:F3} state={player.State}");
            FrameDumper.DumpFrame(f, n, Path.Combine(saveDir, tag));
        };
        return st;
    }

    /// <summary>
    /// 暂停/恢复调度（主轮询循环每拍调用）：到点暂停一次，间隔后恢复一次。
    /// 传输操作前后打印位置/状态/累计音频供给，恢复后连续数拍跟踪供给速率，
    /// 用于判别「恢复后音频停供 / 时钟回跳 / 视频冻结」。
    /// </summary>
    /// <param name="player">播放器。</param>
    /// <param name="opt">场景选项。</param>
    /// <param name="st">场景状态。</param>
    /// <param name="submittedSamples">累计提交音频采样数（每声道）。</param>
    /// <param name="sampleRate">音频采样率（0 = 尚未收到首帧）。</param>
    private static async Task TickScenarioAsync(
        IMediaPlayer player, ScenarioOptions opt, ScenarioState st,
        long submittedSamples, int sampleRate)
    {
        if (opt.PauseAt < 0)
            return;

        double wall = st.Wall.Elapsed.TotalSeconds;
        double submittedSec = sampleRate > 0 ? submittedSamples / (double)sampleRate : 0;

        if (!st.Paused && wall >= opt.PauseAt)
        {
            st.Paused = true;
            st.PauseWall = wall;
            Console.WriteLine($"[SCEN] PAUSE wall={wall:F2}s pos={player.Position.TotalSeconds:F3} " +
                              $"state={player.State} submitted={submittedSec:F2}s dropped={player.VideoDroppedFrames}");
            await player.PauseAsync();
            Console.WriteLine($"[SCEN] PAUSE done state={player.State} pos={player.Position.TotalSeconds:F3}");
            return;
        }

        if (st.Paused && !st.Resumed && wall >= st.PauseWall + opt.ResumeAfter)
        {
            st.Resumed = true;
            Console.WriteLine($"[SCEN] RESUME wall={wall:F2}s pos={player.Position.TotalSeconds:F3} " +
                              $"state={player.State} submitted={submittedSec:F2}s");
            await player.PlayAsync();
            Console.WriteLine($"[SCEN] RESUME done state={player.State} pos={player.Position.TotalSeconds:F3}");
            return;
        }

        // 恢复后 4 秒内每拍跟踪：供给速率（应回到 ~1x）与位置推进（应连续不回跳）。
        if (st.Resumed && wall <= st.PauseWall + opt.ResumeAfter + 4.0)
        {
            Console.WriteLine($"[SCEN] POST wall={wall:F2}s pos={player.Position.TotalSeconds:F3} " +
                              $"state={player.State} submitted={submittedSec:F2}s dropped={player.VideoDroppedFrames}");
        }

        // 第二轮暂停/恢复（恢复后 5 秒再暂停一次）：验证多次暂停恢复的媒体域偏移累计正确。
        if (opt.PauseAt >= 0 && st.Resumed && !st.Paused2 && wall >= st.PauseWall + opt.ResumeAfter + 5.0)
        {
            st.Paused2 = true;
            st.Pause2Wall = wall;
            Console.WriteLine($"[SCEN] PAUSE2 wall={wall:F2}s pos={player.Position.TotalSeconds:F3} submitted={submittedSec:F2}s");
            await player.PauseAsync();
            return;
        }
        if (st.Paused2 && !st.Resumed2 && wall >= st.Pause2Wall + opt.ResumeAfter)
        {
            st.Resumed2 = true;
            Console.WriteLine($"[SCEN] RESUME2 wall={wall:F2}s pos={player.Position.TotalSeconds:F3} submitted={submittedSec:F2}s");
            await player.PlayAsync();
            Console.WriteLine($"[SCEN] RESUME2 done state={player.State} pos={player.Position.TotalSeconds:F3}");
            return;
        }
        if (st.Resumed2 && wall <= st.Pause2Wall + opt.ResumeAfter + 4.0)
        {
            Console.WriteLine($"[SCEN] POST2 wall={wall:F2}s pos={player.Position.TotalSeconds:F3} " +
                              $"state={player.State} submitted={submittedSec:F2}s dropped={player.VideoDroppedFrames}");
        }
    }
}