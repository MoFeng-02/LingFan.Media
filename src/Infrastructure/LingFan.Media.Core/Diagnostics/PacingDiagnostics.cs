using System.Diagnostics;

namespace LingFan.Media.Core;

/// <summary>
/// 播放节奏（frame pacing）与时钟稳定性诊断。
/// </summary>
/// <remarks>
/// <para>环境变量门控，默认全关、零开销（<see cref="Enabled"/> 为 false 时所有记录点都是一次布尔判断）。</para>
/// <list type="bullet">
/// <item><c>LINGFAN_PACING_DIAG=1</c> —— 启用</item>
/// <item><c>LINGFAN_PACING_EVERY=N</c> —— 每 N 次 Present 输出一次滚动报告（默认 100）</item>
/// </list>
/// <para>诊断记录器为进程级静态单例：同时运行多个播放器时统计会混合。
/// 诊断场景恒为单播放器，此简化可接受；生产路径不受影响（默认关闭）。</para>
/// </remarks>
internal static class PacingDiagnostics
{
    /// <summary>是否启用节奏诊断。</summary>
    internal static readonly bool Enabled = ParseBool("LINGFAN_PACING_DIAG");

    /// <summary>每多少次 Present 输出一次滚动报告。</summary>
    internal static readonly int ReportEvery = ParseInt("LINGFAN_PACING_EVERY", 100);

    /// <summary>
    /// 报告的时间兜底间隔（毫秒，默认 2000）。
    /// </summary>
    /// <remarks>
    /// 仅按 Present 次数触发会有致命盲区：若视频帧被整批 <c>Drop</c>，
    /// <c>OnPresent</c> 不被调用 则 永远不出报告 则 现场最严重的时刻反而无输出。
    /// 故 Wait / Drop 分支也轮询本间隔强制出报告。
    /// </remarks>
    internal static readonly int ReportIntervalMs = ParseInt("LINGFAN_PACING_INTERVAL_MS", 2000);

    /// <summary>时钟跳变记录器（由 <c>MediaClock.SyncTo</c> 写入）。</summary>
    internal static readonly ClockJumpRecorder Clock = new();

    /// <summary>呈现节奏记录器（由 <c>VideoPipeline.ProcessFrame</c> 写入）。</summary>
    internal static readonly PresentPacingRecorder Present = new();

    private static bool ParseBool(string name)
    {
        var raw = Environment.GetEnvironmentVariable(name);
        return raw is "1" or "true" or "TRUE" or "yes";
    }

    private static int ParseInt(string name, int fallback)
    {
        var raw = Environment.GetEnvironmentVariable(name);
        return int.TryParse(raw, out var v) && v > 0 ? v : fallback;
    }
}

/// <summary>
/// 时钟跳变记录器。度量 <c>SyncTo</c> 造成的位置不连续量。
/// </summary>
/// <remarks>
/// <para><b>raw drift</b> = 主时钟位置 - 本地推算位置，即"若硬跳会跳多少"。
/// 它度量的是**主时钟（音频提交进度）本身的突发程度**，与是否启用软同步无关。</para>
/// <para><b>applied</b> = 真正施加到时钟的位置变化量。硬跳模式下 applied == raw；
/// 软同步模式下 applied 被低通 + 钳位后应远小于 raw —— 两者之差就是被滤掉的抖动。</para>
/// <para><b>applied &lt; 0 即时钟回退</b>——视频帧的 delta 会突然变大，
/// 已判 Present 的时间点重新变成 Wait，肉眼即「画面回退／停顿」。</para>
/// </remarks>
internal sealed partial class ClockJumpRecorder
{
    private readonly object _lock = new();
    private readonly Stopwatch _wall = Stopwatch.StartNew();
    private int _count;
    private bool _audioDriven;           // 音频真实播放游标已接管主时钟（旁路批内 SyncTo）
    private int _hardSnaps;

    // 相邻两次 SyncTo 的墙钟间隔 —— 用于判定"批内突发"假设
    private double _lastSyncMs = -1;
    private int _gapBurst;          // 间隔 < 1ms：同一批内被连续调用
    private double _maxGapMs;
    private double _sumGap;
    private int _gapCount;

    // 实际施加量
    private int _backward;      // applied < -1ms 的次数
    private int _forward;       // applied > +1ms 的次数
    private double _maxBackwardMs;
    private double _maxForwardMs;
    private double _sumAbs;
    private double _sumSq;

    // 主时钟原始偏差
    private int _rawBackward;
    private double _rawMaxBackwardMs;
    private double _rawMaxForwardMs;
    private double _rawSumAbs;

    /// <summary>记录一次同步。</summary>
    /// <param name="appliedMs">实际施加到时钟的位置变化量（负数 = 时钟回退）。</param>
    /// <param name="rawDriftMs">主时钟与本地推算的原始偏差（硬跳模式下等于 <paramref name="appliedMs"/>）。</param>
    /// <param name="hardSnap">本次是否走了硬赋值。</param>
    internal void Record(double appliedMs, double rawDriftMs, bool hardSnap)
    {
        lock (_lock)
        {
            _count++;
            if (hardSnap) _hardSnaps++;

            double nowMs = _wall.Elapsed.TotalMilliseconds;
            if (_lastSyncMs >= 0)
            {
                double gap = nowMs - _lastSyncMs;
                _gapCount++;
                _sumGap += gap;
                if (gap < 1.0) _gapBurst++;
                if (gap > _maxGapMs) _maxGapMs = gap;
            }
            _lastSyncMs = nowMs;

            _sumAbs += Math.Abs(appliedMs);
            _sumSq += appliedMs * appliedMs;

            if (appliedMs < -1.0)
            {
                _backward++;
                if (appliedMs < _maxBackwardMs) _maxBackwardMs = appliedMs;
            }
            else if (appliedMs > 1.0)
            {
                _forward++;
                if (appliedMs > _maxForwardMs) _maxForwardMs = appliedMs;
            }

            _rawSumAbs += Math.Abs(rawDriftMs);
            if (rawDriftMs < -1.0)
            {
                _rawBackward++;
                if (rawDriftMs < _rawMaxBackwardMs) _rawMaxBackwardMs = rawDriftMs;
            }
            else if (rawDriftMs > _rawMaxForwardMs)
            {
                _rawMaxForwardMs = rawDriftMs;
            }
        }
    }

    /// <summary>标记音频时钟已接管（旁路批内 SyncTo）。仅用于快照文案如实反映状态。</summary>
    internal void MarkAudioDriven()
    {
        lock (_lock) _audioDriven = true;
    }
}
