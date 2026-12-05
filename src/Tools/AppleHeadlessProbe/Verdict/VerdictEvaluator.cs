using AppleHeadlessProbe.Evidence;
using LingFan.Media.Abstractions;

namespace AppleHeadlessProbe.Verdict;

/// <summary>
/// 判定评估器：把观测事实收敛成逐项检查与总判定（像素判据，不虚报通过）。
/// </summary>
/// <remarks>
/// 检查项：1)视频帧输出（&gt;0）2)首帧含真实像素（非零占比 大于等于1% 且非 YUV 全零纯色）
/// 3)自然 Ended（超时不算）4)无致命错误5)时钟推进（末位置 &gt;0）。
/// 音频回调只记录不门禁：--file 素材可能无音轨，有无音频属素材事实而非链路缺陷。
/// </remarks>
internal static class VerdictEvaluator
{
    /// <summary>评估并生成最终判定。</summary>
    /// <param name="frames">帧观测器。</param>
    /// <param name="session">会话观测器。</param>
    /// <param name="player">被测播放器（读丢帧/时长/末位置）。</param>
    /// <param name="audioCallbacks">累计音频回调数。</param>
    /// <param name="timedOut">是否观察超时（未自然 Ended）。</param>
    /// <returns>判定对象（含逐项检查与原因）。</returns>
    public static ProbeVerdict Evaluate(FrameEvidence frames, SessionEvidence session,
        IMediaPlayer player, long audioCallbacks, bool timedOut)
    {
        var checks = new Dictionary<string, bool>();
        var reasons = new List<string>();
        var notes = new List<string>();

        void Check(string name, bool ok, string reason)
        {
            checks[name] = ok;
            if (!ok) reasons.Add(reason);
        }

        long observed = frames.Observed;
        Check("video_frames", observed > 0, $"未观测到任何视频帧出餐（observed={observed}）");

        // YUV(0,0,0) 经 BT.601 limited 映射 约等于 RGB(0,135,0)：全零 DPB 的特征纯色，须显式排除
        var (mr, mg, mb) = frames.FirstFrameMean;
        bool allZeroYuv = mr < 1 && Math.Abs(mg - 135) < 2 && mb < 1;
        bool realPixels = frames.FirstFrameNonZeroPct >= 1.0 && !allZeroYuv;
        Check("first_frame_pixels", realPixels,
            $"首帧无真实像素：非零占比={frames.FirstFrameNonZeroPct:F1}% 均值=({mr:F1},{mg:F1},{mb:F1})" +
            (allZeroYuv ? "（YUV 全零特征色）" : ""));

        Check("natural_ended", session.Ended && !timedOut,
            timedOut ? "观察超时，未自然 Ended" : $"未观测到 Ended（末状态={player.State}）");

        Check("no_fatal_error", session.FatalError is null, $"致命错误：{session.FatalError}");

        Check("clock_advanced", player.Position > TimeSpan.Zero || session.Ended,
            "主时钟未推进（末位置=0 且未 Ended）");

        if (frames.RecordingTruncated)
            notes.Add("原始录制因素材中途变分辨率而截断，录像仅覆盖前段");
        if (audioCallbacks == 0)
            notes.Add("无音频回调（素材可能无音轨；音频不作门禁）");
        // 零拷贝是默认选择，CPU 是兜底：GPU 帧占比作为事实记录（CI 环境是否真走零拷贝由此判读）。
        // 不设门禁——无 Metal 设备的运行环境回落 CPU 属契约行为；CI（Apple Silicon）预期 GpuFrames>0。
        notes.Add($"帧路径: GPU零拷贝={frames.GpuFrames} CPU软拷贝={frames.CpuFrames}" +
            (frames.GpuFrames == 0 ? "（全程 CPU 兜底，检查 Metal 生产者预检日志）" : ""));

        bool pass = checks.Values.All(v => v);
        return new ProbeVerdict
        {
            Pass = pass,
            Checks = checks,
            Reasons = reasons,
            VideoFrames = observed,
            GpuFrames = frames.GpuFrames,
            CpuFrames = frames.CpuFrames,
            AudioCallbacks = audioCallbacks,
            DroppedFrames = player.VideoDroppedFrames,
            DurationSeconds = player.Duration.TotalSeconds,
            SavedPng = frames.SavedPngCount,
            RecordedFrames = frames.RecordedFrames,
            RecordWidth = frames.RecordWidth,
            RecordHeight = frames.RecordHeight,
            FirstFrameNonZeroPct = frames.FirstFrameNonZeroPct,
            FirstFrameMeanR = mr,
            FirstFrameMeanG = mg,
            FirstFrameMeanB = mb,
            Notes = notes,
        };
    }
}