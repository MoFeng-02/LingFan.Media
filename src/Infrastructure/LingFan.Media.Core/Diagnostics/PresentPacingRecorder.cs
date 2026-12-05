using System.Diagnostics;

namespace LingFan.Media.Core;

/// <summary>
/// 呈现节奏记录器。度量相邻两次 Present 的真实墙钟间隔与 PTS 间隔之差。
/// </summary>
/// <remarks>
/// <para>理想节奏：墙钟间隔 约等于 PTS 间隔，jitter 约等于 0。</para>
/// <para><b>突发</b>（间隔 &lt; 5ms）= 多帧被攒住后批量放行，导致肉眼「突然向前」。</para>
/// <para><b>停滞</b>（间隔 &gt; 2 倍标称帧距）= 帧没赶上呈现时刻，导致肉眼「卡住」。</para>
/// <para><b>PTS 倒退</b> = 真实乱序（队列/线程竞态），与时钟无关，性质更严重。</para>
/// </remarks>
internal sealed class PresentPacingRecorder
{
    private readonly object _lock = new();
    private readonly Stopwatch _wall = Stopwatch.StartNew();

    private long _presentCount;
    private long _waitSpins;
    private long _drops;

    private double _lastWallMs = -1;
    private TimeSpan _lastPts = TimeSpan.MinValue;

    // 滚动窗口统计（每次报告后清零）
    private int _winCount;
    private double _winSumGap;
    private double _winSumGapSq;
    private double _winMaxGap;
    private double _winMinGap = double.MaxValue;
    private double _winSumPtsGap;
    private int _winBurst;      // 墙钟间隔 < 5ms
    private int _winStall;      // 墙钟间隔 > 2x 标称
    private int _winPtsBackward;
    private long _winWaitBase;
    private long _winDropBase;
    private int _winQueueSum;

    // Thread.Sleep(1) 实际耗时统计（累计，不随窗口清零）
    private long _sleepCount;
    private double _sleepSum;
    private double _sleepMax;

    // 呈现误差（相对"最早可呈现时刻"偏移，毫秒）：解耦后理想 约等于 0~2ms。
    // 累计量（不随窗口清零）用于观察全局最坏情况。
    private double _sumErr;
    private double _sumErrSq;
    private double _maxErr;
    private double _winSumErr;
    private double _winSumErrSq;

    // 上次出报告的墙钟时刻（时间兜底用）
    private double _lastReportMs;

    /// <summary>记录一次 Present。返回非 null 时表示应输出滚动报告。</summary>
    /// <param name="pts">帧显示时间戳。</param>
    /// <param name="queueDepth">呈现时刻的帧队列深度（>0 表示有前向缓冲，解码已解耦）。</param>
    /// <param name="errMs">呈现误差（相对最早可呈现时刻，毫秒）：理想 约等于 0~2ms。</param>
    internal string? OnPresent(TimeSpan pts, int queueDepth, double errMs)
    {
        lock (_lock)
        {
            _presentCount++;
            double nowMs = _wall.Elapsed.TotalMilliseconds;
            _winQueueSum += queueDepth;

            _sumErr += errMs;
            _sumErrSq += errMs * errMs;
            if (errMs > _maxErr) _maxErr = errMs;

            if (_lastWallMs >= 0)
            {
                double gap = nowMs - _lastWallMs;
                double ptsGap = (pts - _lastPts).TotalMilliseconds;

                _winCount++;
                _winSumGap += gap;
                _winSumGapSq += gap * gap;
                _winSumPtsGap += ptsGap;
                _winSumErr += errMs;
                _winSumErrSq += errMs * errMs;
                if (gap > _winMaxGap) _winMaxGap = gap;
                if (gap < _winMinGap) _winMinGap = gap;
                if (gap < 5.0) _winBurst++;
                if (ptsGap < 0) _winPtsBackward++;
                // 标称帧距用 PTS 间隔近似；PTS 异常时回退到 33ms
                double nominal = ptsGap > 1.0 && ptsGap < 200.0 ? ptsGap : 33.0;
                if (gap > nominal * 2.0) _winStall++;
            }

            _lastWallMs = nowMs;
            _lastPts = pts;

            if (_presentCount % PacingDiagnostics.ReportEvery != 0)
                return null;

            return BuildReportLocked(nowMs);
        }
    }

    /// <summary>
    /// 时间兜底轮询：距上次报告超过 <see cref="PacingDiagnostics.ReportIntervalMs"/> 则强制出一份。
    /// </summary>
    /// <remarks>
    /// 由 Wait / Drop 分支调用。画面冻结时 <see cref="OnPresent"/> 不被调用，
    /// 只有本方法能把"窗口内 Present=0"这一最关键的现场打出来。
    /// </remarks>
    internal string? PollReport()
    {
        lock (_lock)
        {
            double nowMs = _wall.Elapsed.TotalMilliseconds;
            if (nowMs - _lastReportMs < PacingDiagnostics.ReportIntervalMs)
                return null;

            return BuildReportLocked(nowMs);
        }
    }

    private string BuildReportLocked(double nowMs)
    {
        _lastReportMs = nowMs;

        long waits = _waitSpins - _winWaitBase;
        long drops = _drops - _winDropBase;

        string sleepText = _sleepCount > 0
            ? $"等待耗时 均值={_sleepSum / _sleepCount:F2}ms 最大={_sleepMax:F1}ms"
            : "等待耗时未触发";

        string report;
        if (_winCount == 0)
        {
            // 窗口内一次 Present 都没有 —— 这本身就是"画面冻结"的直接证据
            report =
                $"present={_presentCount} 本窗口 Present=0 | Wait自旋={waits} Drop={drops} | {sleepText} " +
                $"=> 画面冻结（{(drops > waits ? "帧被丢弃：时钟超前于视频" : "帧在等待：时钟落后于视频")}）";
        }
        else
        {
            double mean = _winSumGap / _winCount;
            double var = Math.Max(0, _winSumGapSq / _winCount - mean * mean);
            double std = Math.Sqrt(var);
            double ptsMean = _winSumPtsGap / _winCount;
            double avgQueue = (double)_winQueueSum / (_winCount + 1);
            double errMean = _winSumErr / _winCount;
            double errRms = Math.Sqrt(Math.Max(0, _winSumErrSq / _winCount - errMean * errMean));

            string verdict = _winPtsBackward > 0
                ? $"PTS 倒退 {_winPtsBackward} 次 = 真实乱序"
                : std > mean * 0.35
                    ? $"节奏抖动严重（标准差/均值={std / mean:P0}）"
                    : std > mean * 0.18
                        ? "节奏抖动偏大"
                        : "节奏平稳";

            // 解码解耦判据：队列深度均值 > 0 即证明呈现侧永不被饿死（前帧已在缓冲中）。
            string decodeText = avgQueue > 0.5
                ? $"队列深度均值={avgQueue:F1}(解码已解耦)"
                : $"队列深度均值={avgQueue:F1}(仍贴空：解码可能仍饿死呈现)";

            report =
                $"present={_presentCount} 窗口={_winCount} | 墙钟间隔 均值={mean:F1}ms 标准差={std:F1}ms " +
                $"最小={_winMinGap:F1}ms 最大={_winMaxGap:F1}ms | PTS间隔均值={ptsMean:F1}ms | " +
                $"突发(<5ms)={_winBurst} 停滞(>2x)={_winStall} PTS倒退={_winPtsBackward} | " +
                $"Wait自旋={waits} Drop={drops} | {decodeText} | " +
                $"呈现误差 均值={errMean:F1}ms RMS={errRms:F1}ms 全局最大={_maxErr:F1}ms | " +
                $"{sleepText} => {verdict}";
        }

        // 清零滚动窗口（累计量 _sumErr/_sumErrSq/_maxErr 保留以观察全局最坏）
        _winCount = 0;
        _winSumGap = 0;
        _winSumGapSq = 0;
        _winSumPtsGap = 0;
        _winMaxGap = 0;
        _winMinGap = double.MaxValue;
        _winBurst = 0;
        _winStall = 0;
        _winPtsBackward = 0;
        _winQueueSum = 0;
        _winSumErr = 0;
        _winSumErrSq = 0;
        _winWaitBase = _waitSpins;
        _winDropBase = _drops;

        return report;
    }

    /// <summary>记录一次 Wait 自旋。</summary>
    internal void OnWait() => Interlocked.Increment(ref _waitSpins);

    /// <summary>记录一次丢帧。</summary>
    internal void OnDrop() => Interlocked.Increment(ref _drops);

    /// <summary>
    /// 记录一次 <c>Thread.Sleep(1)</c> 的实际耗时（毫秒）。
    /// Windows 默认定时器分辨率 15.6ms，实际耗时远大于 1ms 即证明自旋等待精度不可用。
    /// </summary>
    internal void OnSleepMeasured(double ms)
    {
        lock (_lock)
        {
            _sleepCount++;
            _sleepSum += ms;
            if (ms > _sleepMax) _sleepMax = ms;
        }
    }
}
