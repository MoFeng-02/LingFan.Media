using AwesomeAssertions;

namespace LingFan.Media.Renderers.OpenGL.Tests;

/// <summary>OpenGL 离屏设备上下文与外部资源租约的释放顺序测试，不创建原生窗口或上下文。</summary>
public sealed class OpenGLOffscreenDeviceContextLifetimeTests
{
    /// <summary>上下文自身只持初始一份租约：Dispose 后外部租约仍保活，外部租约释放后销毁回调立即完成。</summary>
    [Fact]
    public void Lifetime_ContextDisposeBeforeExternalLease_DestroysOnlyAfterLastLease()
    {
        var context = new OpenGLOffscreenDeviceContext();
        context.Lifetime.Retain();

        context.Dispose();

        context.Lifetime.Execute(() => 1).Should().Be(1, "外部资源租约仍存活时共享寿命不得关闭");
        context.Lifetime.Release();

        var execute = () => context.Lifetime.Execute(() => 1);
        execute.Should().Throw<ObjectDisposedException>("最后一份外部租约释放后寿命必须归零关闭");
        context.Dispose();
    }
}
