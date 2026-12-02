using LingFan.Media.Abstractions;
using LingFan.Media.Core;

// 帧生命周期探针：引用计数 / 交叠挂起 / 克隆共享 / 拷贝独立 / 多线程原子性。
// 纯托管内存语义验收，不依赖原生后端。退出码 0=全 PASS。
int failures = 0;
void Check(string name, bool ok)
{
    Console.WriteLine($"[{(ok ? "PASS" : "FAIL")}] {name}");
    if (!ok) failures++;
}

static VideoFrame MakeFrame(int len, byte fill)
{
    var res = new SoftwareFrameResource(4, 4, PixelFormat.BGRA32, len);
    res.Data.Span.Fill(fill);
    return new VideoFrame(4, 4, PixelFormat.BGRA32, res, TimeSpan.Zero, TimeSpan.FromMilliseconds(33), true);
}

static FramePool<VideoFrame> NewPool() => new(
    factory: static () => new VideoFrame(),
    reset: static f => f.Reset(0, 0, default, null, default, default, false),
    maxSize: 16);

// 1. Retain 挂起：归还共享帧不复用壳，内容不被改写，挂起期间 Rent 得新壳。
{
    using var pool = NewPool();
    var vf = MakeFrame(64, 0xAB);
    var res = (SoftwareFrameResource)vf.Resource!;
    Check("retain-count2", vf.TryRetain() && res.RefCount == 2);
    pool.Return(vf); // 创建者那份释放，计数 1，壳挂起不入池
    Check("suspend-count1", res.RefCount == 1 && !res.IsDisposed);
    var rented = pool.Rent();
    Check("suspend-rent-new-shell", !ReferenceEquals(rented, vf));
    Check("suspend-content-intact", res.Data.Span[0] == 0xAB);
    vf.Release(); // 最后一份 -> 续体归还壳
    Check("last-release-freed", res.IsDisposed);
}

// 2. Clone 共享：原帧 Dispose 后克隆仍可读；克隆释放后才真释放。
{
    var vf = MakeFrame(64, 0xCD);
    var res = (SoftwareFrameResource)vf.Resource!;
    Check("clone-ok", vf.TryClone(out var clone) && clone != null);
    vf.Dispose();
    Check("clone-original-disposed-resource-alive", !res.IsDisposed && res.Data.Span[0] == 0xCD);
    Check("clone-read", clone!.Resource is SoftwareFrameResource cr && cr.Data.Span[0] == 0xCD);
    clone.Dispose();
    Check("clone-last-freed", res.IsDisposed);
}

// 3. 零拷贝寿命钉扎：归零才 Dispose 所有者，且仅一次。
{
    var owner = new TrackOwner();
    var backing = new byte[64];
    var res = new SoftwareFrameResource(4, 4, PixelFormat.BGRA32, backing, 16, owner);
    res.TryRetain();
    res.Dispose(); // 创建者那份
    Check("pin-owner-alive", owner.Count == 0 && !res.IsDisposed);
    res.Release();
    Check("pin-owner-disposed-once", owner.Count == 1 && res.IsDisposed);
    res.Release(); // 幂等，不再减
    Check("pin-idempotent", owner.Count == 1);
}

// 4. TryCopy 逐字节相等且独立。
{
    var vf = MakeFrame(64, 0x5A);
    Check("copy-ok", vf.TryCopy(out var copy) && copy != null);
    var src = (SoftwareFrameResource)vf.Resource!;
    var dst = (SoftwareFrameResource)copy!.Resource!;
    Check("copy-bytes-equal", src.Data.Span.SequenceEqual(dst.Data.Span));
    Check("copy-stride-preserved", src.Stride == dst.Stride);
    vf.Dispose();
    Check("copy-independent", !dst.IsDisposed && dst.Data.Span[0] == 0x5A);
    copy.Dispose();
}

// 5. 多线程原子性：N 线程各 Retain+Release，计数回到 1，无过度释放。
{
    var res = new SoftwareFrameResource(4, 4, PixelFormat.BGRA32, 64);
    var threads = new Thread[8];
    for (int t = 0; t < threads.Length; t++)
    {
        threads[t] = new Thread(() =>
        {
            for (int i = 0; i < 10000; i++)
            {
                if (res.TryRetain()) res.Release();
            }
        });
        threads[t].Start();
    }
    foreach (var th in threads) th.Join();
    Check("mt-count-back-to-1", res.RefCount == 1 && !res.IsDisposed);
    res.Dispose();
    Check("mt-final-freed", res.IsDisposed);
}

Console.WriteLine(failures == 0 ? "ALL PASS" : $"{failures} FAIL");
return failures == 0 ? 0 : 1;

sealed class TrackOwner : IDisposable
{
    public int Count;
    public void Dispose() => Count++;
}