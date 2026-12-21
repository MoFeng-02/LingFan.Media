using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Consumers;
using NSubstitute;

namespace LingFan.Media.Consumers.Tests.Sinks;

/// <summary>
/// <see cref="ProcessingAudioSink"/> 的无头音频消费契约：回调投递、订阅生命周期、只读借用。
/// 对称于视频侧 <c>ProcessingFrameSink</c>；供频谱分析 / 音量检测 / ML 喂 PCM 等无界面场景。
/// </summary>
/// <remarks>
/// 失效面：订阅泄漏让已 Detach/Dispose 的 sink 继续收 PCM；释放借来的帧会破坏管线所有权。
/// 播放器以 NSubstitute 替身充当事件源。
/// </remarks>
public sealed class ProcessingAudioSinkTests
{
    private static AudioFrame PcmFrame() =>
        new(new byte[1024], 44100, 2, SampleFormat.S16,
            TimeSpan.Zero, TimeSpan.FromMilliseconds(23), 512);

    /// <summary>Consume 把帧交给 onAudio。</summary>
    [Fact]
    public void Consume_InvokesAudioCallback()
    {
        int seen = 0;
        using var sink = new ProcessingAudioSink(_ => Interlocked.Increment(ref seen));

        sink.Consume(PcmFrame());

        seen.Should().Be(1);
    }

    /// <summary>只读借用：Consume 不得 Dispose 外部帧。</summary>
    [Fact]
    public void Consume_DoesNotDisposeBorrowedFrame()
    {
        using var sink = new ProcessingAudioSink(_ => { });
        AudioFrame frame = PcmFrame();

        sink.Consume(frame);

        frame.IsDisposed.Should().BeFalse();
    }

    /// <summary>无回调时 Consume 不抛（纯订阅占位）。</summary>
    [Fact]
    public void Consume_WithoutCallback_DoesNotThrow()
    {
        using var sink = new ProcessingAudioSink();

        var act = () => sink.Consume(PcmFrame());

        act.Should().NotThrow();
    }

    /// <summary>Attach 后播放器音频事件触发消费。</summary>
    [Fact]
    public void Attach_SubscribesToPlayerEvent()
    {
        var player = Substitute.For<IMediaPlayer>();
        int seen = 0;
        using var sink = new ProcessingAudioSink(_ => Interlocked.Increment(ref seen));
        sink.Attach(player);

        player.AudioDataAvailable += Raise.Event<Action<AudioFrame>>(PcmFrame());

        seen.Should().Be(1);
    }

    /// <summary>Attach 幂等换绑：旧播放器事件不再触发。</summary>
    [Fact]
    public void Attach_RebindsAndDetachesPreviousPlayer()
    {
        var first = Substitute.For<IMediaPlayer>();
        var second = Substitute.For<IMediaPlayer>();
        int seen = 0;
        using var sink = new ProcessingAudioSink(_ => Interlocked.Increment(ref seen));

        sink.Attach(first);
        sink.Attach(second);

        first.AudioDataAvailable += Raise.Event<Action<AudioFrame>>(PcmFrame());
        seen.Should().Be(0);

        second.AudioDataAvailable += Raise.Event<Action<AudioFrame>>(PcmFrame());
        seen.Should().Be(1);
    }

    /// <summary>Detach 后事件不再触发。</summary>
    [Fact]
    public void Detach_UnsubscribesFromPlayerEvent()
    {
        var player = Substitute.For<IMediaPlayer>();
        int seen = 0;
        using var sink = new ProcessingAudioSink(_ => Interlocked.Increment(ref seen));
        sink.Attach(player);
        sink.Detach();

        player.AudioDataAvailable += Raise.Event<Action<AudioFrame>>(PcmFrame());

        seen.Should().Be(0);
    }

    /// <summary>Dispose 解除订阅；之后再 Attach 抛 ObjectDisposedException。</summary>
    [Fact]
    public void Dispose_UnsubscribesAndRejectsFurtherAttach()
    {
        var player = Substitute.For<IMediaPlayer>();
        int seen = 0;
        var sink = new ProcessingAudioSink(_ => Interlocked.Increment(ref seen));
        sink.Attach(player);
        sink.Dispose();

        player.AudioDataAvailable += Raise.Event<Action<AudioFrame>>(PcmFrame());
        seen.Should().Be(0);

        var act = () => sink.Attach(Substitute.For<IMediaPlayer>());
        act.Should().Throw<ObjectDisposedException>();
    }

    /// <summary>Attach null 播放器抛参数异常。</summary>
    [Fact]
    public void Attach_NullPlayer_Throws()
    {
        using var sink = new ProcessingAudioSink();

        var act = () => sink.Attach(null!);

        act.Should().Throw<ArgumentNullException>();
    }
}
