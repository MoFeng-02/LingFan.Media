using AwesomeAssertions;
using LingFan.Media.Renderers.Shared;

namespace LingFan.Media.Renderers.Shared.Tests;

/// <summary>共享 GPU 资源租约的销毁时序、幂等释放与关闭后访问测试。</summary>
public sealed class SharedResourceLifetimeTests
{
    /// <summary>工厂先释放时，克隆帧持有的租约仍阻止底层资源销毁。</summary>
    [Fact]
    public void Release_FactoryBeforeFrame_DefersDestructionUntilLastLease()
    {
        var releaseCount = 0;
        var lifetime = new SharedResourceLifetime(() => releaseCount++);
        lifetime.Retain();

        lifetime.Release();
        releaseCount.Should().Be(0);

        lifetime.Release();
        releaseCount.Should().Be(1);
    }

    /// <summary>最后一份租约释放后，额外释放不会重复执行底层销毁。</summary>
    [Fact]
    public void Release_AfterLastLease_DoesNotDestroyAgain()
    {
        var releaseCount = 0;
        var lifetime = new SharedResourceLifetime(() => releaseCount++);
        lifetime.Retain();
        lifetime.Release();

        lifetime.Release();
        releaseCount.Should().Be(1);
        lifetime.Release();
        releaseCount.Should().Be(1);
    }

    /// <summary>资源关闭后拒绝新增租约和原生调用。</summary>
    [Fact]
    public void Closed_RejectsRetainAndNativeOperation()
    {
        var lifetime = new SharedResourceLifetime(() => { });
        lifetime.Release();

        lifetime.TryRetain().Should().BeFalse();
        var retain = () => lifetime.Retain();
        retain.Should().Throw<ObjectDisposedException>();
        var execute = () => lifetime.Execute(() => 1);
        execute.Should().Throw<ObjectDisposedException>();
    }

    /// <summary>销毁回调执行期间持有互斥锁，其他线程在回调结束前无法取得同一锁。</summary>
    [Fact]
    public void ReleaseCallback_HoldsSynchronizationRootDuringCallback()
    {
        SharedResourceLifetime? lifetime = null;
        using var enteredCallback = new ManualResetEventSlim(false);
        using var releaseCallback = new ManualResetEventSlim(false);
        using var probeFinished = new ManualResetEventSlim(false);
        var acquiredByOther = true;

        lifetime = new SharedResourceLifetime(() =>
        {
            enteredCallback.Set();
            releaseCallback.WaitHandle.WaitOne(5000);
        });

        var releaser = new Thread(() => lifetime.Release());
        releaser.Start();
        try
        {
            enteredCallback.WaitHandle.WaitOne(5000).Should().BeTrue("销毁回调应被触发");

            var probe = new Thread(() =>
            {
                bool entered = Monitor.TryEnter(lifetime.SyncRoot, 200);
                if (entered)
                    Monitor.Exit(lifetime.SyncRoot);
                acquiredByOther = entered;
                probeFinished.Set();
            });
            probe.Start();

            probeFinished.WaitHandle.WaitOne(5000).Should().BeTrue();
            probe.Join(5000).Should().BeTrue();
            acquiredByOther.Should().BeFalse("回调仍在执行时 SyncRoot 必须仍由释放方持有");
        }
        finally
        {
            releaseCallback.Set();
            releaser.Join(5000).Should().BeTrue();
        }
    }
}
