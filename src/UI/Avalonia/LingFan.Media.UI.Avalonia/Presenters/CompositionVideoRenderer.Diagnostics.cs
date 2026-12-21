using System;
using System.Diagnostics;
using System.Text;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.UI.Avalonia;

// CompositionVideoRenderer 的上屏诊断职责段（部分类，由 CompositionVideoRenderer.cs 按职责拆分，编译期等价）。
// 逐帧事件先写环形缓冲、不逐帧打日志（呈现线程为实时线程）；仅异常（丢帧 / 慢上屏 / 停摆）即时记一条，
// 停摆时整体转储最近事件。事件携带生产者写入序号（SharedGpuSurfaceDescriptor.WriteSequence），
// 与共享表面源侧的写入诊断（同一序号）逐帧对应：源侧卡在第 N 帧时，本段能指出消费侧在第 N-1 帧处于什么状态。
internal sealed partial class CompositionVideoRenderer
{
    // 环形缓冲条数：每帧约 4 条事件，256 条约覆盖 60fps 下 1 秒、30fps 下 2 秒的历史。
    private const int DiagRingSize = 256;
    // 上屏任务耗时超过此值即记一条（消费侧变慢，是丢帧与停摆的前兆）。
    private const double SlowPresentMs = 100.0;
    // 消费侧停摆判据：上屏任务未完成且距最近一次提交已超过此秒数。
    private const double DiagStallSec = 2.0;
    // 心跳间隔（秒）：仅在期间有完成/丢帧时打印，避免暂停期刷屏。
    private const double DiagHeartbeatSec = 5.0;
    // 丢帧日志限频：首次与每 N 次记一条。
    private const int DropLogInterval = 30;

    private readonly object _diagLock = new();
    private readonly DiagEntry[] _diagRing = new DiagEntry[DiagRingSize];
    private int _diagCount;
    private int _presentOutstanding;
    private long _presentCalls;
    private long _presentInFlight;
    private long _presentEnterQpc;
    private long _presentEnterCall;
    private long _lastSubmitQpc;
    private long _oldestOutstandingSeq;
    private long _droppedFrames;
    private long _completedFrames;
    private long _slowPresents;
    private long _maxPresentUs;
    private long _lastHeartbeatQpc;
    private long _lastHeartbeatCompleted;
    private Timer? _diagTimer;

    /// <summary>环形缓冲里的一条上屏事件。</summary>
    /// <param name="Seq">生产者写入序号（0 = 该事件发生时生产者序号尚不可得）。</param>
    /// <param name="Event">事件名（进入 / 写入完成 / 提交上屏 / 上屏完成 / 丢帧原因）。</param>
    /// <param name="ElapsedMs">该事件相对其起点经过的毫秒数（无计时语义的事件为 0）。</param>
    /// <param name="Outstanding">记录时刻尚未完成的上屏任务数。</param>
    private readonly record struct DiagEntry(long Seq, string Event, double ElapsedMs, int Outstanding);

    /// <summary>懒启动诊断看门狗（首次 Present 时创建，Detach 时停止）。</summary>
    private void EnsureDiagTimer()
    {
        if (Volatile.Read(ref _diagTimer) is not null)
            return;
        var timer = new Timer(DiagTick, null, 1000, 1000);
        if (Interlocked.CompareExchange(ref _diagTimer, timer, null) is not null)
            timer.Dispose();
    }

    /// <summary>停止诊断看门狗（Detach/Dispose 时调用）。</summary>
    private void StopDiagTimer()
    {
        var timer = Interlocked.Exchange(ref _diagTimer, null);
        timer?.Dispose();
    }

    /// <summary>把一条上屏事件写入环形缓冲（不写日志）。</summary>
    /// <param name="seq">生产者写入序号（未知传 0）。</param>
    /// <param name="evt">事件名。</param>
    /// <param name="elapsedMs">相对该事件起点的毫秒数。</param>
    private void DiagRecord(long seq, string evt, double elapsedMs)
    {
        int outstanding = Volatile.Read(ref _presentOutstanding);
        lock (_diagLock)
        {
            _diagRing[_diagCount % DiagRingSize] = new DiagEntry(seq, evt, elapsedMs, outstanding);
            _diagCount++;
        }
    }

    /// <summary>管线线程进入 Present（尚未拿到生产者序号）。</summary>
    private void DiagPresentEnter()
    {
        long call = Interlocked.Increment(ref _presentCalls);
        Volatile.Write(ref _presentEnterCall, call);
        Volatile.Write(ref _presentEnterQpc, Stopwatch.GetTimestamp());
        Volatile.Write(ref _presentInFlight, 1);
        DiagRecord(0, "Present进入", 0);
    }

    /// <summary>管线线程离开 TryWriteFrame（返回即解除「未返回」标记）。</summary>
    /// <param name="seq">生产者写入序号（写入失败时为 0）。</param>
    /// <param name="written">生产者是否交付了有效描述符。</param>
    private void DiagPresentExit(long seq, bool written)
    {
        Volatile.Write(ref _presentInFlight, 0);
        DiagRecord(seq, written ? "写入完成" : "写入失败", 0);
    }

    /// <summary>记录一次丢帧（限频打日志，其余只进环形缓冲）。</summary>
    /// <param name="seq">生产者写入序号（未知传 0）。</param>
    /// <param name="reason">丢帧原因（写进日志与环形缓冲的短语）。</param>
    private void DiagDropped(long seq, string reason)
    {
        long n = Interlocked.Increment(ref _droppedFrames);
        DiagRecord(seq, reason, 0);
        if (n == 1 || (n % DropLogInterval) == 0)
            _logger.LogInformation("CompositionVideoRenderer 丢帧（{Reason}），帧={Seq} 累计={N}。", reason, seq, n);
    }

    /// <summary>帧已提交给合成器（信号量获取开始）：计未完成数并记封送延迟。</summary>
    /// <param name="seq">生产者写入序号。</param>
    /// <param name="writeQpc">生产侧写入完成时刻（用于算 UI 线程封送延迟）。</param>
    private void DiagSubmitted(long seq, long writeQpc)
    {
        int n = Interlocked.Increment(ref _presentOutstanding);
        if (n == 1)
            Volatile.Write(ref _oldestOutstandingSeq, seq);
        Volatile.Write(ref _lastSubmitQpc, Stopwatch.GetTimestamp());
        DiagRecord(seq, "提交上屏", Stopwatch.GetElapsedTime(writeQpc).TotalMilliseconds);
    }

    /// <summary>上屏任务结束（信号量归还完成或失败）：记等待耗时并减未完成数。</summary>
    /// <param name="seq">生产者写入序号。</param>
    /// <param name="submitQpc">提交时刻（用于算等待耗时）。</param>
    /// <param name="ok">任务是否成功完成。</param>
    /// <param name="failReason">失败原因短语（成功时忽略）。</param>
    private void DiagCompleted(long seq, long submitQpc, bool ok, string? failReason)
    {
        double ms = Stopwatch.GetElapsedTime(submitQpc).TotalMilliseconds;
        Interlocked.Decrement(ref _presentOutstanding);
        if (ok)
            Interlocked.Increment(ref _completedFrames);
        DiagRecord(seq, ok ? "上屏完成" : "上屏失败", ms);

        long us = (long)(ms * 1000);
        long prev = Volatile.Read(ref _maxPresentUs);
        while (us > prev && Interlocked.CompareExchange(ref _maxPresentUs, us, prev) != prev)
            prev = Volatile.Read(ref _maxPresentUs);

        if (!ok)
        {
            DiagDropped(seq, failReason ?? "上屏任务失败");
            return;
        }
        if (ms >= SlowPresentMs)
        {
            Interlocked.Increment(ref _slowPresents);
            _logger.LogInformation(
                "CompositionVideoRenderer 上屏等待耗时 {Ms:F1}ms（阈值 {Threshold:F0}ms），帧={Seq} 未完成={Outstanding}。",
                ms, SlowPresentMs, seq, Volatile.Read(ref _presentOutstanding));
        }
    }

    /// <summary>看门狗：检出消费侧停摆与管线线程未返回两种形态，并按心跳打印计数。</summary>
    private void DiagTick(object? state)
    {
        if (_disposed)
            return;
        long now = Stopwatch.GetTimestamp();

        int outstanding = Volatile.Read(ref _presentOutstanding);
        if (outstanding > 0
            && Stopwatch.GetElapsedTime(Volatile.Read(ref _lastSubmitQpc), now).TotalSeconds >= DiagStallSec)
        {
            double sec = Stopwatch.GetElapsedTime(Volatile.Read(ref _lastSubmitQpc), now).TotalSeconds;
            _logger.LogError(
                "[CVS-STALL] 消费侧上屏任务未完成：最早未完成帧={Seq} 未完成={N} 距最近提交={Sec:F1}s（合成器未归还信号量或上屏任务挂起）。",
                Volatile.Read(ref _oldestOutstandingSeq), outstanding, sec);
            DumpDiagRing();
            return;
        }

        if (Volatile.Read(ref _presentInFlight) == 1
            && Stopwatch.GetElapsedTime(Volatile.Read(ref _presentEnterQpc), now).TotalSeconds >= DiagStallSec)
        {
            double sec = Stopwatch.GetElapsedTime(Volatile.Read(ref _presentEnterQpc), now).TotalSeconds;
            _logger.LogError(
                "[CVS-DUMP] 管线线程未从 TryWriteFrame 返回：最近调用序号={Call} 已停留={Sec:F1}s（消费侧无未完成上屏任务时出现，即生产侧提交阻塞）。",
                Volatile.Read(ref _presentEnterCall), sec);
            DumpDiagRing();
            return;
        }

        long completed = Volatile.Read(ref _completedFrames);
        if (completed == Volatile.Read(ref _lastHeartbeatCompleted))
            return;
        if (Stopwatch.GetElapsedTime(Volatile.Read(ref _lastHeartbeatQpc), now).TotalSeconds < DiagHeartbeatSec)
            return;
        Volatile.Write(ref _lastHeartbeatQpc, now);
        Volatile.Write(ref _lastHeartbeatCompleted, completed);
        _logger.LogInformation(
            "CompositionVideoRenderer 上屏心跳：完成={Done} 丢帧={Dropped} 慢上屏={Slow} 最长等待={MaxMs:F1}ms 未完成={Outstanding}。",
            completed, Volatile.Read(ref _droppedFrames), Volatile.Read(ref _slowPresents),
            Volatile.Read(ref _maxPresentUs) / 1000.0, outstanding);
    }

    /// <summary>把环形缓冲里最近的事件整体转储成一条日志（新在下）。</summary>
    private void DumpDiagRing()
    {
        StringBuilder sb = new();
        int n;
        lock (_diagLock)
        {
            n = Math.Min(_diagCount, DiagRingSize);
            int start = _diagCount - n;
            for (int i = 0; i < n; i++)
            {
                DiagEntry e = _diagRing[(start + i) % DiagRingSize];
                sb.Append('[').Append(i).Append("] 帧=").Append(e.Seq).Append(' ').Append(e.Event)
                  .Append(" 耗时=").Append(e.ElapsedMs.ToString("F1")).Append("ms 未完成=").Append(e.Outstanding).Append('\n');
            }
        }
        _logger.LogError("CompositionVideoRenderer 最近上屏事件（{N} 条，新在下）：\n{Dump}", n, sb.ToString());
    }
}
