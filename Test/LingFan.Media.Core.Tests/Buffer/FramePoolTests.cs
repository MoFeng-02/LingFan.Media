using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Core;

namespace LingFan.Media.Core.Tests;

/// <summary>
/// <see cref="FramePool{T}"/> 的租还语义：池空走工厂、归还走重置回调、池满与已释放时销毁而非入池、
/// 资源仍被共享时挂起直到最后一份引用释放。
/// </summary>
/// <remarks>
/// 池的核心风险是「壳被复用但资源还没释放」——那会让上一帧的数据出现在下一帧上。
/// 用例因此重点覆盖挂起分支：共享引用存在时壳必须等最后一份引用释放才回到池里。
/// </remarks>
public sealed class FramePoolTests
{
    private static FramePool<VideoFrame> Pool(int maxSize = 16, List<VideoFrame>? created = null)
    {
        return new FramePool<VideoFrame>(() =>
        {
            var frame = new VideoFrame();
            created?.Add(frame);
            return frame;
        }, reset: null, maxSize: maxSize);
    }

    private static VideoFrame WithResource(int width = 4, int height = 4)
    {
        var frame = new VideoFrame();
        frame.Reset(width, height, PixelFormat.YUV420P,
            new SoftwareFrameResource(width, height, PixelFormat.YUV420P, 64),
            TimeSpan.Zero, TimeSpan.FromMilliseconds(40), keyFrame: true);
        return frame;
    }

    /// <summary>空池时走工厂创建。</summary>
    [Fact]
    public void Rent_OnEmptyPool_InvokesFactory()
    {
        var created = new List<VideoFrame>();
        using FramePool<VideoFrame> pool = Pool(created: created);

        VideoFrame first = pool.Rent();
        VideoFrame second = pool.Rent();

        created.Should().HaveCount(2);
        first.Should().NotBeSameAs(second);
    }

    /// <summary>归还后再次租用拿到同一个壳（复用生效）。</summary>
    [Fact]
    public void Rent_AfterReturn_ReusesSameInstance()
    {
        using FramePool<VideoFrame> pool = Pool();
        VideoFrame frame = pool.Rent();

        pool.Return(frame);
        VideoFrame again = pool.Rent();

        again.Should().BeSameAs(frame);
    }

    /// <summary>池满时归还的帧被销毁而非堆积。</summary>
    [Fact]
    public void Return_WhenPoolFull_DisposesFrame()
    {
        using FramePool<VideoFrame> pool = Pool(maxSize: 1);
        VideoFrame first = WithResource();
        VideoFrame second = WithResource();

        pool.Return(first);   // 入池
        pool.Return(second);  // 池已满 → 销毁

        second.IsDisposed.Should().BeTrue();
    }

    /// <summary>池释放后归还的帧被销毁，不再入池。</summary>
    [Fact]
    public void Return_AfterPoolDisposed_DisposesFrame()
    {
        FramePool<VideoFrame> pool = Pool();
        VideoFrame frame = WithResource();
        pool.Dispose();

        pool.Return(frame);

        frame.IsDisposed.Should().BeTrue();
    }

    /// <summary>池释放时销毁池内所有残留帧。</summary>
    [Fact]
    public void Dispose_DisposesPooledFrames()
    {
        FramePool<VideoFrame> pool = Pool();
        VideoFrame frame = WithResource();
        pool.Return(frame);

        pool.Dispose();

        frame.IsDisposed.Should().BeTrue();
    }

    /// <summary>资源仍被共享时挂起：壳不入池，等最后一份引用释放后才回来。</summary>
    [Fact]
    public void Return_WithOutstandingReference_SuspendsUntilLastRelease()
    {
        var created = new List<VideoFrame>();
        using FramePool<VideoFrame> pool = Pool(created: created);
        VideoFrame frame = WithResource();
        var resource = (SoftwareFrameResource)frame.Resource!;

        resource.TryRetain().Should().BeTrue();   // 计数 2
        pool.Return(frame);                        // 挂起，壳不入池

        VideoFrame fresh = pool.Rent();
        fresh.Should().NotBeSameAs(frame, "壳还在挂起，不该被复用");

        resource.Release();                        // 计数归零 → 回调触发 Return → 入池
        VideoFrame reused = pool.Rent();
        reused.Should().BeSameAs(frame);
    }

    /// <summary>挂起分支不影响非共享帧的正常入池。</summary>
    [Fact]
    public void Return_WithoutOutstandingReference_EnqueuesImmediately()
    {
        using FramePool<VideoFrame> pool = Pool();
        VideoFrame frame = WithResource();

        pool.Return(frame);
        VideoFrame reused = pool.Rent();

        reused.Should().BeSameAs(frame);
    }

    /// <summary>非零拷贝的帧（无 SoftwareFrameResource）直接走入池分支。</summary>
    [Fact]
    public void Return_FrameWithoutSoftwareResource_EnqueuesImmediately()
    {
        using FramePool<VideoFrame> pool = Pool();
        var frame = new VideoFrame();
        frame.Reset(2, 2, PixelFormat.YUV420P,
            new SoftwareFrameResource(2, 2, PixelFormat.YUV420P, new byte[16]),
            TimeSpan.Zero, TimeSpan.FromMilliseconds(40), keyFrame: true);

        pool.Return(frame);

        pool.Rent().Should().BeSameAs(frame);
    }

    /// <summary>归还 null 抛参数异常，而不是静默忽略。</summary>
    [Fact]
    public void Return_Null_Throws()
    {
        using FramePool<VideoFrame> pool = Pool();

        var act = () => pool.Return(null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("frame");
    }

    /// <summary>工厂为 null 时构造失败，避免运行到第一次 Rent 才炸。</summary>
    [Fact]
    public void Constructor_NullFactory_Throws()
    {
        var act = () => new FramePool<VideoFrame>(null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("factory");
    }

    /// <summary>maxSize 非正时回落到默认 16，而不是变成无界池。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_NonPositiveMaxSize_FallsBackToDefault(int maxSize)
    {
        using var pool = new FramePool<VideoFrame>(() => new VideoFrame(), maxSize: maxSize);
        var frames = new List<VideoFrame>();
        for (int i = 0; i < 20; i++)
            frames.Add(pool.Rent());

        foreach (VideoFrame frame in frames)
            pool.Return(frame);

        // 默认 16：前 16 个入池，后 4 个被销毁
        frames.Count(f => f.IsDisposed).Should().Be(4);
    }

    /// <summary>Dispose 与 Return 竞态：已通过处置检查、正在 reset 的帧，入池后仍必须被销毁。</summary>
    /// <remarks>
    /// 用阻塞的 reset 回调确定性构造竞态窗口：Return 停在入池前，Dispose 先行排空，
    /// 放行后 Return 把帧推入已处置的池——若入池后不复检处置标记，帧将永久遗留。
    /// </remarks>
    [Fact]
    public async Task Return_RacingDispose_FrameIsDisposed()
    {
        var ct = TestContext.Current.CancellationToken;
        using var resetEntered = new ManualResetEventSlim(false);
        using var resetGate = new ManualResetEventSlim(false);
        using var pool = new FramePool<VideoFrame>(
            () => new VideoFrame(),
            reset: _ => { resetEntered.Set(); resetGate.Wait(ct); });
        VideoFrame frame = WithResource();

        Task returnTask = Task.Run(() => pool.Return(frame), ct);
        try
        {
            resetEntered.Wait(ct);
            pool.Dispose();
            resetGate.Set();
            await returnTask.WaitAsync(TimeSpan.FromSeconds(5), ct);
        }
        finally
        {
            resetGate.Set();
        }

        frame.IsDisposed.Should().BeTrue("Dispose/Return 竞态下帧必须被销毁，不得遗留在已处置的池中");
    }
}
