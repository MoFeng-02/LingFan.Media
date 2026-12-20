namespace LingFan.Media.Backends.FFmpeg.Interop;

/// <summary>托管时间戳与 FFmpeg 流时间基单位之间的换算。</summary>
internal static class FFmpegTimestamp
{
    /// <summary>
    /// 把托管时间戳换算为流时间基单位（如 1/30 秒的帧序号）。
    /// </summary>
    /// <remarks>
    /// 四舍五入而非截断：解封装器给出的时间戳已按 ticks 取整，略小于整数个单位
    /// （如 1/30 秒时间基下的 333333 ticks 除以 333333.33…）截断后会丢成前一个单位，
    /// 相邻帧因此拿到相同 PTS。
    /// </remarks>
    /// <param name="timestamp">托管时间戳。</param>
    /// <param name="timeBaseSeconds">流时间基（秒）。</param>
    /// <returns>流时间基单位下的时间戳；时间基无效时返回 <see cref="FF.AV_NOPTS_VALUE"/>。</returns>
    public static long ToStreamUnits(TimeSpan timestamp, double timeBaseSeconds) =>
        timeBaseSeconds > 0
            ? (long)Math.Round(timestamp.TotalSeconds / timeBaseSeconds, MidpointRounding.AwayFromZero)
            : FF.AV_NOPTS_VALUE;
}
