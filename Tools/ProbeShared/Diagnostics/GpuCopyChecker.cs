using System.Collections.Concurrent;
using LingFan.Media.Abstractions;
using LingFan.Media.Consumers;

namespace ProbeShared;

/// <summary>GPU 帧独立副本验收：比较原始平面，并在原帧归还后继续读取副本。</summary>
/// <remarks>设备副本必须拥有不同原生纹理句柄，CPU 回退也必须是独立内存；无客观像素证据不判通过。</remarks>
public sealed class GpuCopyChecker : IDisposable
{
    private readonly ProcessingFrameSink _sink;
    private readonly ConcurrentQueue<PendingCopy> _pending = new();
    private long _sequence;
    private long _tested;
    private long _deviceCopies;
    private long _cpuFallbacks;
    private long _verified;
    private long _released;
    private long _failures;
    private int _sampleSaved;

    /// <summary>创建并订阅播放器的 GPU 帧。</summary>
    /// <param name="player">目标播放器。</param>
    /// <param name="evidenceDir">可选像素证据目录；指定时保存首帧有效原始平面。</param>
    public GpuCopyChecker(IMediaPlayer player, string? evidenceDir = null)
    {
        EvidenceDir = evidenceDir;
        if (evidenceDir is not null) Directory.CreateDirectory(evidenceDir);
        _sink = new ProcessingFrameSink(onGpu: OnGpu);
        _sink.Attach(player);
        Console.WriteLine("帧独立副本: --gpu-copy，逐帧比较原始平面，跨回调复验并检查二次复制");
    }

    /// <summary>像素证据目录；未指定时不落盘。</summary>
    public string? EvidenceDir { get; }

    /// <summary>受测、设备副本、CPU 回退、复验通过、已释放、失败计数。</summary>
    public (long Tested, long DeviceCopies, long CpuFallbacks, long Verified, long Released, long Failures) Counts =>
        (Interlocked.Read(ref _tested), Interlocked.Read(ref _deviceCopies),
         Interlocked.Read(ref _cpuFallbacks), Interlocked.Read(ref _verified),
         Interlocked.Read(ref _released), Interlocked.Read(ref _failures));

    /// <summary>首条失败原因。</summary>
    public string? FirstError { get; private set; }

    /// <summary>所有副本均已释放且至少一帧通过像素、独立性和二次复制验收。</summary>
    public bool Passed
    {
        get
        {
            var c = Counts;
            return c.Tested > 0 && c.Failures == 0 && c.Verified == c.Tested && c.Released == c.Tested;
        }
    }

    private void OnGpu(IGpuFrameResource resource, VideoFrame frame)
    {
        long seq = Interlocked.Increment(ref _sequence);
        Interlocked.Increment(ref _tested);
        VideoFrame? copy = null;
        try
        {
            if (resource is not IGpuTextureResource texture)
                throw new NotSupportedException("设备帧不是可回读纹理，无法形成像素证据");
            PixelSnapshot source = Read(texture);
            if (!frame.TryCopy(out copy) || copy?.Resource is null)
                throw new InvalidOperationException("TryCopy 未产生副本");

            bool device = copy.Resource is IGpuTextureResource;
            if (copy.Resource is IGpuTextureResource copiedTexture)
            {
                if (copiedTexture.NativeTextureHandle == nint.Zero ||
                    copiedTexture.NativeTextureHandle == texture.NativeTextureHandle)
                    Fail("设备副本与源纹理句柄相同或无效");
            }
            else if (copy.Resource is not ISoftwareFrameResource)
            {
                Fail($"副本不是可读取的设备或 CPU 资源：{copy.Resource.GetType().Name}");
            }

            PixelSnapshot copied = Read(copy.Resource);
            if (!source.Matches(copied, out string? reason)) Fail(reason ?? "副本像素不一致");
            if (device) Interlocked.Increment(ref _deviceCopies);
            else Interlocked.Increment(ref _cpuFallbacks);
            if (EvidenceDir is not null && Interlocked.Exchange(ref _sampleSaved, 1) == 0)
                SaveSample(source, copied);

            _pending.Enqueue(new PendingCopy(copy, source, seq));
            copy = null;
            VerifyOlderCopies(seq);
        }
        catch (Exception ex)
        {
            Fail($"帧 {seq} 复制检查失败：{ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
        }
        finally
        {
            if (copy is not null)
            {
                copy.Dispose();
                Interlocked.Increment(ref _released);
            }
        }
    }

    private void VerifyOlderCopies(long currentSequence)
    {
        while (_pending.TryPeek(out PendingCopy? pending) && pending.Sequence < currentSequence)
        {
            if (!_pending.TryDequeue(out PendingCopy? copy)) break;
            VerifyAndRelease(copy);
        }
    }

    private void VerifyAndRelease(PendingCopy copy)
    {
        try
        {
            PixelSnapshot afterReturn = Read(copy.Frame.Resource!);
            if (!copy.Source.Matches(afterReturn, out string? reason))
                Fail($"原帧归还后的副本{reason}");
            if (!copy.Frame.TryCopy(out VideoFrame? second) || second?.Resource is null)
                throw new InvalidOperationException("副本的二次 TryCopy 未产生副本");
            using (second)
            {
                if (second.Resource is IGpuTextureResource secondTexture)
                {
                    if (secondTexture.NativeTextureHandle == nint.Zero)
                        Fail("二次设备副本句柄无效");
                    if (copy.Frame.Resource is IGpuTextureResource firstTexture &&
                        secondTexture.NativeTextureHandle == firstTexture.NativeTextureHandle)
                        Fail("二次设备副本仍复用原纹理句柄");
                }
                if (!copy.Source.Matches(Read(second.Resource), out string? secondReason))
                    Fail($"二次副本{secondReason}");
            }
            Interlocked.Increment(ref _verified);
        }
        catch (Exception ex)
        {
            Fail($"跨回调副本复验异常：{ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
        }
        finally
        {
            copy.Frame.Dispose();
            Interlocked.Increment(ref _released);
        }
    }

    private static PixelSnapshot Read(IFrameResource resource) => resource switch
    {
        IGpuTextureResource texture => ReadTexture(texture),
        ISoftwareFrameResource software => PixelSnapshot.From(software),
        _ => throw new NotSupportedException($"资源 {resource.GetType().Name} 没有像素读取契约。"),
    };

    private static PixelSnapshot ReadTexture(IGpuTextureResource texture)
    {
        using var readback = texture.ReadbackToCpu();
        return PixelSnapshot.From(readback);
    }

    private void SaveSample(PixelSnapshot source, PixelSnapshot copy)
    {
        for (int plane = 0; plane < source.Planes.Count; plane++)
        {
            File.WriteAllBytes(Path.Combine(EvidenceDir!, $"source-plane-{plane}.bin"), source.Planes[plane]);
            File.WriteAllBytes(Path.Combine(EvidenceDir!, $"copy-plane-{plane}.bin"), copy.Planes[plane]);
        }
        File.WriteAllText(Path.Combine(EvidenceDir!, "first-frame.txt"),
            $"width={source.Width}{Environment.NewLine}height={source.Height}{Environment.NewLine}format={source.Format}{Environment.NewLine}planes={source.Planes.Count}{Environment.NewLine}");
    }

    /// <summary>输出计数对账，并释放尚未复验的末尾副本。</summary>
    /// <returns>已通过完整判据且计数闭合时返回 true。</returns>
    public bool PrintReport()
    {
        while (_pending.TryDequeue(out PendingCopy? pending))
            VerifyAndRelease(pending);

        var c = Counts;
        Console.WriteLine();
        Console.WriteLine("=== GPU 独立副本验收 ===");
        Console.WriteLine($"受测 {c.Tested}，设备副本 {c.DeviceCopies}，CPU 回退 {c.CpuFallbacks}");
        Console.WriteLine($"跨回调复验 {c.Verified}，副本释放 {c.Released}，失败 {c.Failures}");
        if (FirstError is not null) Console.WriteLine($"首条失败：{FirstError}");
        bool passed = Passed;
        Console.WriteLine(passed ? "判定：PASS，像素、独立性、二次复制与释放对账闭合" : "判定：FAIL，完整复制判据未满足");
        return passed;
    }

    private void Fail(string reason)
    {
        Interlocked.Increment(ref _failures);
        FirstError ??= reason;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _sink.Dispose();
        while (_pending.TryDequeue(out PendingCopy? pending))
        {
            pending.Frame.Dispose();
            Interlocked.Increment(ref _released);
        }
    }

    private sealed record PendingCopy(VideoFrame Frame, PixelSnapshot Source, long Sequence);
}
