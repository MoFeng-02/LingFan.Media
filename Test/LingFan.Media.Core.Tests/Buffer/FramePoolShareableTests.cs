using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Core;

namespace LingFan.Media.Core.Tests;

/// <summary>
/// <see cref="FramePool{T}"/> 交叠挂起对「任意可共享资源」成立，而不仅是 CPU 软帧。
/// </summary>
/// <remarks>
/// <para>GPU 零拷贝帧（如 Android AHardwareBuffer）与软帧一样可被下游 Retain/Clone 跨回调持有。
/// 池归还时只要资源仍被共享，就必须挂起壳、不得重置复用——否则消费者手里的帧会被下一帧覆盖。
/// 本组用一个纯托管、忠实实现 <see cref="IShareableFrameResource"/> 计数语义的资源来验证池的通用行为，
/// 不依赖任何具体 GPU 后端（真句柄归平台探针）。</para>
/// <para>失效面：池若只对某一具体资源类型挂起，其它可共享 GPU 帧会在共享期间被提前复用（use-after-free / 数据串帧）。</para>
/// </remarks>
public sealed class FramePoolShareableTests
{
    private static FramePool<VideoFrame> PoolWithReset()
    {
        return new FramePool<VideoFrame>(
            factory: static () => new VideoFrame(),
            reset: static f => f.Reset(0, 0, default, null, default, default, false),
            maxSize: 16);
    }

    private static VideoFrame FrameWith(ShareableResource resource)
    {
        var frame = new VideoFrame();
        frame.Reset(2, 2, PixelFormat.RGBA32, resource,
            TimeSpan.Zero, TimeSpan.FromMilliseconds(40), keyFrame: true);
        return frame;
    }

    /// <summary>非软帧的可共享资源被 Retain 后归还：壳挂起、资源不被重置，最后一份释放才回收。</summary>
    [Fact]
    public void Return_SharedNonSoftwareResource_SuspendsUntilLastRelease()
    {
        using FramePool<VideoFrame> pool = PoolWithReset();
        var resource = new ShareableResource();
        VideoFrame frame = FrameWith(resource);

        resource.TryRetain().Should().BeTrue();   // 计数 2：创建者 + 下游
        pool.Return(frame);                        // 应挂起，壳不入池

        pool.Rent().Should().NotBeSameAs(frame, "共享引用仍在，壳不该被复用");
        resource.IsDisposed.Should().BeFalse("共享期间底层不得释放");
        frame.Resource.Should().BeSameAs(resource, "挂起期间壳不得清空资源");

        resource.Release();                        // 最后一份 → 续体触发 Return → 入池
        pool.Rent().Should().BeSameAs(frame);
    }

    /// <summary>未共享的非软帧可共享资源归还后立即入池（挂起分支不误伤正常路径）。</summary>
    [Fact]
    public void Return_UnsharedNonSoftwareResource_EnqueuesImmediately()
    {
        using FramePool<VideoFrame> pool = PoolWithReset();
        var resource = new ShareableResource();
        VideoFrame frame = FrameWith(resource);

        pool.Return(frame);

        pool.Rent().Should().BeSameAs(frame);
    }

    /// <summary>多份共享引用：须全部释放后壳才回收，期间壳一直被挂起。</summary>
    [Fact]
    public void Return_MultipleOutstandingReferences_SuspendsUntilAllReleased()
    {
        using FramePool<VideoFrame> pool = PoolWithReset();
        var resource = new ShareableResource();
        VideoFrame frame = FrameWith(resource);

        resource.TryRetain().Should().BeTrue();   // 2
        resource.TryRetain().Should().BeTrue();   // 3
        pool.Return(frame);                        // 释放创建者那份 → 2，挂起

        pool.Rent().Should().NotBeSameAs(frame);
        resource.Release();                        // 1，仍共享
        pool.Rent().Should().NotBeSameAs(frame, "仍有引用，壳继续挂起");
        resource.Release();                        // 0 → 回收
        pool.Rent().Should().BeSameAs(frame);
    }

    /// <summary>
    /// 纯托管可共享资源：忠实实现 <see cref="IShareableFrameResource"/> 的原子计数与归零续体，
    /// 语义与 Android AHardwareBuffer 资源一致，但不触碰任何原生句柄。
    /// </summary>
    private sealed class ShareableResource : IShareableFrameResource
    {
        private int _refCount = 1;
        private Action? _onLastRelease;

        public int Width => 2;

        public int Height => 2;

        public PixelFormat Format => PixelFormat.RGBA32;

        public int RefCount => System.Threading.Volatile.Read(ref _refCount);

        public bool IsDisposed => System.Threading.Volatile.Read(ref _refCount) <= 0;

        public bool TryRetain()
        {
            int cur;
            do
            {
                cur = System.Threading.Volatile.Read(ref _refCount);
                if (cur <= 0) return false;
            } while (System.Threading.Interlocked.CompareExchange(ref _refCount, cur + 1, cur) != cur);
            return true;
        }

        public bool Release()
        {
            int cur;
            do
            {
                cur = System.Threading.Volatile.Read(ref _refCount);
                if (cur <= 0) return false;
            } while (System.Threading.Interlocked.CompareExchange(ref _refCount, cur - 1, cur) != cur);
            if (cur - 1 == 0)
                _onLastRelease?.Invoke();
            return true;
        }

        public void SetLastReleaseCallback(Action callback) => _onLastRelease = callback;

        public bool TryCopy(out IFrameResource? copy)
        {
            copy = null;
            return false;
        }

        public void Dispose() => Release();
    }
}
