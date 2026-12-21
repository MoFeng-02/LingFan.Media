using LingFan.Media.Abstractions;
using LingFan.Media.Outputs.OHAudio;
using Microsoft.Extensions.Logging.Abstractions;

namespace LingFan.Media.Outputs.OHAudio.Tests;

// 平台门控与工厂契约判据：非 OHOS 运行时必须显式拒绝（fail-closed），注册本身不触原生。
// 红的时候说明门控被移除（桌面误入原生路径会 DllNotFound 而非可回退异常）、门控先置位了初始化状态，
// 或工厂不再为每个会话新建实例。
public class PlatformGateTests
{
    [Fact]
    public void RuntimeProbe_OnDesktop_ReturnsFalse()
    {
        // 本测试工程跑在桌面：系统无 OH_AudioStreamBuilder_Create 导出，探测必须为 false。
        OHAudioRuntime.IsOpenHarmony.Should().BeFalse();
    }

    [Fact]
    public async Task InitializeAsync_OnDesktop_ThrowsPlatformNotSupported()
    {
        using var output = new OHAudioOutput(NullLogger<OHAudioOutput>.Instance);

        var act = async () => await output.InitializeAsync(TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<PlatformNotSupportedException>();
    }

    [Fact]
    public async Task InitializeAsync_AfterFailedGate_CalledAgain_StillThrowsPlatformNotSupported()
    {
        // 门控在状态置位之前：首次失败不得留下「已初始化」状态导致第二次误报 InvalidOperation。
        using var output = new OHAudioOutput(NullLogger<OHAudioOutput>.Instance);
        var ct = TestContext.Current.CancellationToken;
        var first = async () => await output.InitializeAsync(ct);
        await first.Should().ThrowAsync<PlatformNotSupportedException>();

        var second = async () => await output.InitializeAsync(ct);

        await second.Should().ThrowAsync<PlatformNotSupportedException>();
    }

    [Fact]
    public void Initialize_BeforeInitializeAsync_ThrowsInvalidOperation()
    {
        using var output = new OHAudioOutput(NullLogger<OHAudioOutput>.Instance);

        var act = () => output.Initialize(48000, 2);

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Submit_BeforeInitializeAsync_ThrowsInvalidOperation()
    {
        // 未通过 InitializeAsync 门控时首帧不得惰性初始化：直接拒绝（不触碰原生库）。
        using var output = new OHAudioOutput(NullLogger<OHAudioOutput>.Instance);
        var frame = new AudioFrame(new byte[4], 48000, 1, SampleFormat.S16,
            TimeSpan.Zero, TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 48000), 1);

        var act = () => output.Submit(frame);

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Factory_Create_ReturnsFreshInstances()
    {
        var factory = new OHAudioOutputFactory(NullLoggerFactory.Instance);

        using var first = factory.Create();
        using var second = factory.Create();

        first.Should().NotBeNull();
        second.Should().NotBeNull();
        first.Should().NotBeSameAs(second);
    }
}
