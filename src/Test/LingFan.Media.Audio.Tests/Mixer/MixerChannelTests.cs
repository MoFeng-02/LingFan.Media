using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Audio.Tests.Fakes;

namespace LingFan.Media.Audio.Tests.Mixer;

/// <summary>
/// <see cref="MixerChannel"/> 的环形缓冲：先进先出顺序、跨投递续读、
/// 容量自增长后的数据保序、以及环形回绕时的读写位置。
/// </summary>
/// <remarks>
/// <para>通道是「解码线程写、混音线程读」的交接点，读写位置算错的表现是
/// 偶发的顺序错乱或周期性咔哒声——两者都极难从听感反推到某个取模运算。</para>
/// <para>用例刻意在容量边界与回绕点上取数：环形缓冲的错法几乎都在
/// 「写满一圈之后」才显形，只投递一帧永远测不出来。</para>
/// </remarks>
public sealed class MixerChannelTests
{
    /// <summary>单次投递后按顺序读回，采样值不变。</summary>
    [Fact]
    public void SubmitThenRead_ReturnsSamplesInOrder()
    {
        using var channel = new MixerChannel("chan");
        channel.Submit(FrameBytes.F32Frame(48000, 1, 0.1f, 0.2f, 0.3f));
        var output = new float[3];

        int read = channel.Read(output);

        read.Should().Be(3);
        output.Should().Equal(0.1f, 0.2f, 0.3f);
    }

    /// <summary>两次投递的采样按投递顺序拼接，不互相覆盖。</summary>
    [Fact]
    public void MultipleSubmits_AreConcatenated()
    {
        using var channel = new MixerChannel("chan");
        channel.Submit(FrameBytes.F32Frame(48000, 1, 0.1f, 0.2f));
        channel.Submit(FrameBytes.F32Frame(48000, 1, 0.3f, 0.4f));
        var output = new float[4];

        channel.Read(output).Should().Be(4);

        output.Should().Equal(0.1f, 0.2f, 0.3f, 0.4f);
    }

    /// <summary>部分读取后剩余采样仍在缓冲里，下次读取接着上次的位置。</summary>
    [Fact]
    public void PartialRead_ResumesFromWhereItStopped()
    {
        using var channel = new MixerChannel("chan");
        channel.Submit(FrameBytes.F32Frame(48000, 1, 0.1f, 0.2f, 0.3f, 0.4f));
        var first = new float[2];
        var second = new float[2];

        channel.Read(first);
        channel.Read(second);

        first.Should().Equal(0.1f, 0.2f);
        second.Should().Equal(0.3f, 0.4f);
    }

    /// <summary>缓冲空时读取返回 0，不抛异常也不返回垃圾数据。</summary>
    [Fact]
    public void Read_OnEmptyChannel_ReturnsZero()
    {
        using var channel = new MixerChannel("chan");
        var output = new float[4];

        channel.Read(output).Should().Be(0);
    }

    /// <summary>请求多于可用采样时只返回可用数量，不补零。</summary>
    [Fact]
    public void Read_RequestsMoreThanAvailable_ReturnsAvailableCount()
    {
        using var channel = new MixerChannel("chan");
        channel.Submit(FrameBytes.F32Frame(48000, 1, 0.5f, 0.6f));
        var output = new float[8];

        channel.Read(output).Should().Be(2);
        output[..2].Should().Equal(0.5f, 0.6f);
    }

    /// <summary>
    /// 写入量远超初始容量后仍保持顺序：这跨过了自增长与环形回绕两条路径。
    /// </summary>
    /// <remarks>容量按 1024 起步翻倍，写入 3000 个采样必然触发增长与多次回绕。</remarks>
    [Fact]
    public void SubmitBeyondInitialCapacity_PreservesOrder()
    {
        using var channel = new MixerChannel("chan");
        var samples = new float[3000];
        for (int i = 0; i < samples.Length; i++) samples[i] = i / 4096f;

        channel.Submit(FrameBytes.F32Frame(48000, 1, samples));
        var output = new float[samples.Length];
        int read = channel.Read(output);

        read.Should().Be(samples.Length);
        output.Should().Equal(samples);
    }

    /// <summary>边写边读（模拟真实交替节奏）时内容不错位。</summary>
    /// <remarks>第二次读取只取回第二次投递的两个采样，返回值是可用数而不是请求数。</remarks>
    [Fact]
    public void InterleavedWriteAndRead_PreservesOrder()
    {
        using var channel = new MixerChannel("chan");
        var output = new float[3];

        channel.Submit(FrameBytes.F32Frame(48000, 1, 1f, 2f));
        channel.Read(output.AsSpan(0, 2)).Should().Be(2);
        channel.Submit(FrameBytes.F32Frame(48000, 1, 3f, 4f));
        channel.Read(output).Should().Be(2);

        output[..2].Should().Equal(3f, 4f);
    }

    /// <summary>交错采样按声道数拆分，读回时保持交错布局。</summary>
    [Fact]
    public void SubmitStereo_PreservesInterleavedLayout()
    {
        using var channel = new MixerChannel("chan");
        channel.Submit(FrameBytes.F32Frame(48000, 2, 0.1f, -0.1f, 0.2f, -0.2f));
        var output = new float[4];

        channel.Read(output).Should().Be(4);

        output.Should().Equal(0.1f, -0.1f, 0.2f, -0.2f);
    }

    /// <summary>输入声道数记录最近一次投递的声道数，供混音器做声道映射。</summary>
    [Fact]
    public void InputChannels_ReflectsMostRecentSubmit()
    {
        using var channel = new MixerChannel("chan");

        channel.Submit(FrameBytes.F32Frame(48000, 2, 0f, 0f));
        channel.InputChannels.Should().Be(2);

        channel.Submit(FrameBytes.F32Frame(48000, 1, 0f));
        channel.InputChannels.Should().Be(1);
    }

    /// <summary>S16 帧按 32768 归一到 float，与解码侧基准一致。</summary>
    [Fact]
    public void SubmitS16_NormalizesByDecoderScale()
    {
        using var channel = new MixerChannel("chan");
        channel.Submit(FrameBytes.S16Frame(48000, 1, short.MinValue, -16384, 0, 16384));
        var output = new float[4];

        channel.Read(output).Should().Be(4);

        output.Should().Equal(-1f, -0.5f, 0f, 0.5f);
    }

    /// <summary>S32 帧按 2147483648 归一到 float。</summary>
    [Fact]
    public void SubmitS32_NormalizesByDecoderScale()
    {
        using var channel = new MixerChannel("chan");
        channel.Submit(FrameBytes.S32Frame(48000, 1, int.MinValue, 0, int.MaxValue));
        var output = new float[3];

        channel.Read(output).Should().Be(3);

        output.Should().Equal(-1f, 0f, 1f);
    }

    /// <summary>清空后缓冲变空，但通道仍可继续投递。</summary>
    [Fact]
    public void Clear_DropsBufferedSamples()
    {
        using var channel = new MixerChannel("chan");
        channel.Submit(FrameBytes.F32Frame(48000, 1, 0.5f, 0.6f));

        channel.Clear();
        var output = new float[2];

        channel.Read(output).Should().Be(0);

        channel.Submit(FrameBytes.F32Frame(48000, 1, 0.7f));
        channel.Read(output).Should().Be(1);
        output[0].Should().Be(0.7f);
    }

    /// <summary>音量越界时钳制在 [0,1]。</summary>
    [Theory]
    [InlineData(2f, 1f)]
    [InlineData(-0.5f, 0f)]
    [InlineData(0.25f, 0.25f)]
    public void Volume_OutOfRange_Clamps(float assigned, float expected)
    {
        using var channel = new MixerChannel("chan");

        channel.Volume = assigned;

        channel.Volume.Should().Be(expected);
    }

    /// <summary>通道默认激活且未静音，刚创建即可参与混音。</summary>
    [Fact]
    public void NewChannel_IsActiveAndUnmuted()
    {
        using var channel = new MixerChannel("chan");

        channel.IsActive.Should().BeTrue();
        channel.IsMuted.Should().BeFalse();
        channel.Volume.Should().Be(1f);
    }

    /// <summary>停用与激活可反复切换。</summary>
    [Fact]
    public void DeactivateThenActivate_TogglesState()
    {
        using var channel = new MixerChannel("chan");

        channel.Deactivate();
        channel.IsActive.Should().BeFalse();

        channel.Activate();
        channel.IsActive.Should().BeTrue();
    }

    /// <summary>名称为空引用时构造直接拒绝。</summary>
    [Fact]
    public void Constructor_NullName_Throws()
    {
        Action act = () => _ = new MixerChannel(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    /// <summary>投递空引用帧时拒绝，不静默忽略了事。</summary>
    [Fact]
    public void Submit_NullFrame_Throws()
    {
        using var channel = new MixerChannel("chan");

        Action act = () => channel.Submit(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    /// <summary>
    /// 投递不接管帧的所有权：投递后帧仍归调用方，可继续读取其数据。
    /// </summary>
    /// <remarks>调用方（管线转换）在投递后立即 Dispose 该帧，通道若也持有并释放就会二次释放。</remarks>
    [Fact]
    public void Submit_DoesNotTakeOwnershipOfFrame()
    {
        using var channel = new MixerChannel("chan");
        var frame = FrameBytes.F32Frame(48000, 1, 0.5f);

        channel.Submit(frame);

        frame.IsDisposed.Should().BeFalse();
        frame.Dispose();
    }

    /// <summary>释放后再投递抛已释放异常，而不是静默丢数据。</summary>
    [Fact]
    public void Submit_AfterDispose_Throws()
    {
        var channel = new MixerChannel("chan");
        channel.Dispose();

        Action act = () => channel.Submit(FrameBytes.F32Frame(48000, 1, 0.5f));

        act.Should().Throw<ObjectDisposedException>();
    }
}
