using System.Collections.Concurrent;
using LingFan.Media.Abstractions;
using LingFan.Media.GPUShare.Android;

namespace LingFan.Media.MauiProbe;

/// <summary>
/// Android AHB 帧所有权验收：证明 MediaCodec 零拷贝帧（AHardwareBuffer）可被下游 Retain/Clone 跨回调持有。
/// </summary>
/// <remarks>
/// <para>判据与 ProbeShared.GpuRetainChecker 同口径：回调内 TryClone 取独立共享包装（零拷贝），
/// 管线随后归还本帧；下一帧回调时校验先前克隆仍存活（句柄未变且资源未释放 = 未发生拷贝/重导入），然后释放。
/// 克隆是最后一份引用时底层才 AHardwareBuffer_release。</para>
/// <para>AHB 分配用法为 GPU 专用（无 CPU 读位），无 CPU 回读桥——跨回调存活以句柄同一性证明，
/// 像素有效性由渲染路径证明（与 Linux GL 端点同口径）。</para>
/// <para>本路径帧不入池（解码器逐帧新建壳）；帧池交叠挂起分支由入池路径（Windows 探针 / Core 测试）另行验证。</para>
/// </remarks>
internal sealed class AhbRetainChecker : IDisposable
{
    private readonly IMediaPlayer _player;
    private readonly ConcurrentQueue<Retained> _pending = new();
    private long _callbackSeq;
    private long _cloned;
    private long _verified;
    private long _released;
    private long _fail;
    private long _nonAhbFrames;
    private int _reported;

    /// <summary>初始化并挂到播放器帧事件。</summary>
    public AhbRetainChecker(IMediaPlayer player)
    {
        _player = player;
        player.VideoFrameAvailable += OnFrame;
        Console.WriteLine("[AHB-RETAIN] 验收已挂：回调内 TryClone 持有 AHB 帧，跨回调校验零拷贝存活后释放");
    }

    /// <summary>首条失败原因。</summary>
    public string? FirstError { get; private set; }

    private void OnFrame(VideoFrame frame)
    {
        if (frame.Resource is not AndroidHardwareBufferFrameResource ahb)
        {
            Interlocked.Increment(ref _nonAhbFrames);
            return;
        }

        long seq = Interlocked.Increment(ref _callbackSeq);
        if (!frame.TryClone(out VideoFrame? clone) || clone is null)
        {
            Fail("AHB 帧 TryClone 返回 false（资源不可共享）");
            return;
        }
        Interlocked.Increment(ref _cloned);
        _pending.Enqueue(new Retained(clone, ahb.AhbHandle, seq));
        Drain(seq);
    }

    private void Drain(long currentSeq)
    {
        while (_pending.TryPeek(out Retained? head) && head.Seq < currentSeq)
        {
            if (!_pending.TryDequeue(out Retained? r)) break;
            VerifyAndRelease(r);
        }
    }

    private void VerifyAndRelease(Retained r)
    {
        try
        {
            if (r.Held.Resource is not AndroidHardwareBufferFrameResource held)
            {
                Fail("克隆资源类型异常（非 AHB 承载）");
            }
            else if (held.IsDisposed)
            {
                Fail("持有期间资源被提前释放（计数归零早于克隆释放）");
            }
            else if (held.AhbHandle == IntPtr.Zero || held.AhbHandle != r.Handle)
            {
                Fail("持有期间 AHB 句柄失效或变化（发生了拷贝/重导入，非零拷贝持有）");
            }
            else
            {
                Interlocked.Increment(ref _verified);
            }
        }
        catch (Exception ex)
        {
            Fail($"校验异常 {ex.GetType().Name}: {ex.Message}（帧#{r.Seq}）\n{ex.StackTrace}");
        }
        finally
        {
            r.Held.Dispose();   // 释放克隆那份引用；最后一份时底层才 release
            Interlocked.Increment(ref _released);
        }
    }

    private void Fail(string reason)
    {
        Interlocked.Increment(ref _fail);
        FirstError ??= reason;
    }

    /// <summary>收尾：释放仍在队列中的克隆（最后一帧没有「下一帧」触发校验）。</summary>
    public void Finish()
    {
        while (_pending.TryDequeue(out Retained? r))
        {
            r.Held.Dispose();
            Interlocked.Increment(ref _released);
        }
    }

    /// <summary>收尾并打印所有权验收报告（计数对账 + 判定）。播放结束与释放时各调一次，至多打印一次。</summary>
    public void PrintReport()
    {
        if (Interlocked.Exchange(ref _reported, 1) != 0) return;
        Finish();
        long cloned = Interlocked.Read(ref _cloned);
        long verified = Interlocked.Read(ref _verified);
        long released = Interlocked.Read(ref _released);
        long fail = Interlocked.Read(ref _fail);
        long nonAhb = Interlocked.Read(ref _nonAhbFrames);
        Console.WriteLine("[AHB-RETAIN] === AHB 帧所有权验收（TryClone 跨回调零拷贝持有）===");
        Console.WriteLine($"[AHB-RETAIN] 克隆 AHB 帧 : {cloned}   非 AHB 帧 : {nonAhb}");
        Console.WriteLine($"[AHB-RETAIN] 跨回调校验 : {verified}   释放 : {released}   失败 : {fail}");
        if (FirstError != null) Console.WriteLine($"[AHB-RETAIN] 首条失败原因 : {FirstError}");
        bool leaked = cloned != released;
        string verdict = fail > 0
            ? $"FAIL——{fail} 帧所有权验收失败（不可共享/持有失效/校验失败）"
            : cloned == 0
                ? "无 AHB 帧可测（本次未产生 AHB 零拷贝帧，检查 EnableHardwareZeroCopy 与解码器日志）"
                : leaked
                    ? $"FAIL——引用泄漏（克隆 {cloned} ≠ 释放 {released}）"
                    : "PASS——AHB 帧可 Clone 跨回调零拷贝持有，句柄未变、资源存活，引用全部归还";
        Console.WriteLine($"[AHB-RETAIN] 判定 : {verdict}");
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Finish();
        _player.VideoFrameAvailable -= OnFrame;
    }

    private sealed record Retained(VideoFrame Held, IntPtr Handle, long Seq);
}
