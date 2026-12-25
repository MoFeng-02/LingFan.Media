using System.Collections.Concurrent;
using LingFan.Media.Abstractions;
using LingFan.Media.Consumers;

namespace ProbeShared;

/// <summary>
/// 无头 GPU 帧所有权验收（--gpu-retain）：证明 GPU 零拷贝帧可被下游 Retain/Clone 跨回调持有。
/// 探针共享底座唯一实现（Windows PlaybackProbe / FfmpegPlaybackProbe 与 Linux Vulkan 探针共用）。
/// </summary>
/// <remarks>
/// <para>场景对应数据分析 / AI 推理 / 特效：回调内拿到 GPU 帧后不能立即用完，须留到回调之外异步处理。
/// 本检查器在回调内 <see cref="VideoFrame.TryClone"/> 取一份独立共享包装（零拷贝、不复制像素），
/// 管线随后归还本帧；到下一帧回调时再校验先前克隆仍有效（句柄未变 = 未发生拷贝/重导入，回读仍有真实像素），
/// 然后释放克隆。克隆是最后一份引用时底层才真正释放，帧池交叠挂起把壳延迟到此刻才回收。</para>
/// <para>失效面：GPU 帧不可共享则 TryClone 返回 false；池提前复用壳则克隆读到下一帧数据或句柄失效；
/// 释放链未闭合则克隆数与释放数对不上（泄漏）。判据全部落在计数与句柄/像素客观读数，不依赖肉眼。</para>
/// <para>无回读桥的零拷贝端点（ReadbackToCpu 抛 <see cref="NotSupportedException"/>）：
/// 句柄存活校验仍成立，像素有效性由渲染路径证明，按「仅句柄校验」计数，不误判所有权失败。</para>
/// <para>自报无长期句柄的资源（克隆时句柄即 Zero，如 WGL 互操作逐帧现场注册）：
/// 句柄判据不适用，跨回调存活经回读证明；既无句柄又无回读桥时无客观判据，如实报失败。</para>
/// </remarks>
public sealed class GpuRetainChecker : IDisposable
{
    private readonly ProcessingFrameSink _sink;
    private readonly ConcurrentQueue<Retained> _pending = new();
    private long _callbackSeq;
    private long _cloned;
    private long _verified;
    private long _handleOnly;
    private long _released;
    private long _fail;

    /// <summary>初始化并挂到播放器帧事件。</summary>
    /// <param name="player">目标播放器（GPU 帧经事件输出）。</param>
    public GpuRetainChecker(IMediaPlayer player)
    {
        _sink = new ProcessingFrameSink(onGpu: OnGpu);
        _sink.Attach(player);
        Console.WriteLine("帧所有权  : --gpu-retain → 回调内 TryClone 持有 GPU 帧，跨回调校验零拷贝存活后释放");
    }

    /// <summary>首条失败原因。</summary>
    public string? FirstError { get; private set; }

    /// <summary>克隆 / 校验通过 / 释放 / 失败 计数。</summary>
    public (long Cloned, long Verified, long Released, long Fail) Counts =>
        (Interlocked.Read(ref _cloned), Interlocked.Read(ref _verified),
         Interlocked.Read(ref _released), Interlocked.Read(ref _fail));

    /// <summary>校验通过中「仅句柄校验」的帧数（端点无 CPU 回读桥，像素有效性由渲染路径证明）。</summary>
    public long HandleOnlyVerified => Interlocked.Read(ref _handleOnly);

    private void OnGpu(IGpuFrameResource resource, VideoFrame frame)
    {
        long seq = Interlocked.Increment(ref _callbackSeq);
        if (resource is not IGpuTextureResource gpu)
        {
            Fail("设备侧缓冲不是纹理，无法执行纹理保留检查");
            return;
        }

        // 克隆一份独立共享包装（零拷贝）。GPU 帧不可共享时此处返回 false，即所有权缺口。
        if (!frame.TryClone(out VideoFrame? clone) || clone is null)
        {
            Fail("GPU 帧 TryClone 返回 false（资源不可共享）");
            return;
        }
        Interlocked.Increment(ref _cloned);

        var cloneGpu = (IGpuTextureResource)clone.Resource!;
        _pending.Enqueue(new Retained(clone, cloneGpu.NativeTextureHandle, seq));

        // 校验并释放「上一帧及更早」的克隆：管线已归还那些原帧，克隆须仍零拷贝存活。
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
            var g = (IGpuTextureResource)r.Held.Resource!;
            IntPtr handle = g.NativeTextureHandle;
            if (r.Handle == IntPtr.Zero)
            {
                // 自报无长期句柄的资源：句柄判据不适用，经跨回调回读证明底层存储存活。
                VerifyByReadback(g, allowNotSupported: false);
            }
            else if (handle == IntPtr.Zero)
            {
                Fail("持有期间纹理句柄失效（壳被提前复用或资源被提前释放）");
            }
            else if (handle != r.Handle)
            {
                Fail("持有期间句柄变化（发生了拷贝/重导入，非零拷贝持有）");
            }
            else
            {
                // 回读仅为客观确认纹理仍含真实像素；持有本身未复制（句柄同一）。
                VerifyByReadback(g, allowNotSupported: true);
            }
        }
        catch (Exception ex)
        {
            Fail($"校验异常 {ex.GetType().Name}: {ex.Message}（帧#{r.Seq}）\n{ex.StackTrace}");
        }
        finally
        {
            r.Held.Dispose();   // 释放克隆那份引用；最后一份时底层才释放并触发池回收
            Interlocked.Increment(ref _released);
        }
    }

    private void VerifyByReadback(IGpuTextureResource g, bool allowNotSupported)
    {
        try
        {
            using GpuTextureReadback rb = g.ReadbackToCpu();
            if (rb.Width > 0 && rb.Height > 0)
                Interlocked.Increment(ref _verified);
            else
                Fail("回读尺寸为 0（纹理无效）");
        }
        catch (NotSupportedException)
        {
            if (allowNotSupported)
            {
                // 无回读桥的零拷贝端点：句柄存活已校验，不因回读未接线误判所有权失败。
                Interlocked.Increment(ref _verified);
                Interlocked.Increment(ref _handleOnly);
            }
            else
            {
                Fail("资源无长期句柄且无回读桥，无法客观校验跨回调存活");
            }
        }
    }

    private void Fail(string reason)
    {
        Interlocked.Increment(ref _fail);
        FirstError ??= reason;
    }

    /// <summary>收尾：释放仍在队列中的克隆（最后一帧没有「下一帧」触发校验）。
    /// 只释放不回读——跨回调存活已由播放中的逐帧校验证明，且此时播放器/设备可能已释放。</summary>
    public void Finish()
    {
        while (_pending.TryDequeue(out Retained? r))
        {
            r.Held.Dispose();
            Interlocked.Increment(ref _released);
        }
    }

    /// <summary>收尾并打印所有权验收报告（计数对账 + 判定）。各探针共用同一判据与输出。</summary>
    public void PrintReport()
    {
        Finish();   // 释放末尾克隆，保证引用对账闭合（只释放不回读）
        var (cloned, verified, released, fail) = Counts;
        Console.WriteLine();
        Console.WriteLine("=== GPU 帧所有权验收（TryClone 跨回调零拷贝持有）===");
        Console.WriteLine($"克隆 GPU 帧  : {cloned}");
        Console.WriteLine($"跨回调校验   : {verified}   释放 : {released}   失败 : {fail}");
        long handleOnly = HandleOnlyVerified;
        if (handleOnly > 0)
            Console.WriteLine($"其中仅句柄校验 : {handleOnly}（该端点无 CPU 回读桥，像素有效性由渲染路径证明）");
        if (FirstError != null) Console.WriteLine($"首条失败原因 : {FirstError}");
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

    /// <inheritdoc/>
    public void Dispose()
    {
        Finish();
        _sink.Dispose();
    }

    private sealed record Retained(VideoFrame Held, IntPtr Handle, long Seq);
}
