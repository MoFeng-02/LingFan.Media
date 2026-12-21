using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Audio.Tests.Fakes;

namespace LingFan.Media.Audio.Tests.Mixer;

/// <summary>
/// <see cref="AudioMixer"/> 的求和与声道映射：多通道叠加后钳制到满量程、
/// 输入声道数到输出声道数的各条转换分支、音量与静音对贡献的影响。
/// </summary>
/// <remarks>
/// <para>混音器的错法听起来都像「爆音」而不是「无声」，靠耳朵几乎无法定位是哪条分支。
/// 用例因此把每条声道映射分支单独钉一个用例，用「只在一侧放非零值」的输入
/// 让错误分支的输出立刻表现为某个通道上的意外数值。</para>
/// <para>叠加后必须钳制：两个 0.8 相加是 1.6，直接写进 PCM 会按位回绕成负值，
/// 听感是一声爆响而不是削波失真。</para>
/// </remarks>
public sealed class AudioMixerTests
{
    /// <summary>单通道同声道数时数值原样通过，只受通道音量与总音量缩放。</summary>
    [Fact]
    public void Mix_SingleStereoChannel_PassesSamplesThrough()
    {
        using var mixer = new AudioMixer(new MixerSettings { Channels = 2, SampleFormat = SampleFormat.F32 });
        var channel = mixer.CreateChannel("main");
        channel.Submit(FrameBytes.F32Frame(48000, 2, 0.25f, -0.5f, 0.75f, -1f));

        var frame = mixer.Mix(2);

        FrameBytes.ReadF32(frame.Data.Span).Should().Equal(0.25f, -0.5f, 0.75f, -1f);
    }

    /// <summary>两个通道的同一采样相加后越过满量程，结果被钳制到 1 而不是回绕。</summary>
    [Fact]
    public void Mix_TwoChannelsOverflow_ClampsToFullScale()
    {
        using var mixer = new AudioMixer(new MixerSettings { Channels = 2, SampleFormat = SampleFormat.F32 });
        mixer.CreateChannel("a").Submit(FrameBytes.F32Frame(48000, 2, 0.8f, -0.8f));
        mixer.CreateChannel("b").Submit(FrameBytes.F32Frame(48000, 2, 0.8f, -0.8f));

        var frame = mixer.Mix(1);

        FrameBytes.ReadF32(frame.Data.Span).Should().Equal(1f, -1f);
    }

    /// <summary>两个通道的同一采样相加未越界时如实求和。</summary>
    [Fact]
    public void Mix_TwoChannelsWithinRange_Sums()
    {
        using var mixer = new AudioMixer(new MixerSettings { Channels = 2, SampleFormat = SampleFormat.F32 });
        mixer.CreateChannel("a").Submit(FrameBytes.F32Frame(48000, 2, 0.25f, 0.5f));
        mixer.CreateChannel("b").Submit(FrameBytes.F32Frame(48000, 2, 0.125f, -0.25f));

        var frame = mixer.Mix(1);

        FrameBytes.ReadF32(frame.Data.Span).Should().Equal(0.375f, 0.25f);
    }

    /// <summary>单声道输入进立体声输出时复制到两个声道，不是只填左声道。</summary>
    [Fact]
    public void Mix_MonoInputIntoStereoOutput_DuplicatesToBothChannels()
    {
        using var mixer = new AudioMixer(new MixerSettings { Channels = 2, SampleFormat = SampleFormat.F32 });
        mixer.CreateChannel("mono").Submit(FrameBytes.F32Frame(48000, 1, 0.5f, -0.25f));

        var frame = mixer.Mix(2);

        FrameBytes.ReadF32(frame.Data.Span).Should().Equal(0.5f, 0.5f, -0.25f, -0.25f);
    }

    /// <summary>立体声输入进单声道输出时取两声道平均，不是取左声道丢弃右声道。</summary>
    [Fact]
    public void Mix_StereoInputIntoMonoOutput_AveragesBothChannels()
    {
        using var mixer = new AudioMixer(new MixerSettings { Channels = 1, SampleFormat = SampleFormat.F32 });
        mixer.CreateChannel("stereo").Submit(FrameBytes.F32Frame(48000, 2, 0.5f, -0.5f, 0.8f, 0.2f));

        var frame = mixer.Mix(2);

        FrameBytes.ReadF32(frame.Data.Span).Should().Equal(0f, 0.5f);
    }

    /// <summary>立体声进 5.1 时只填前左前右，其余四个声道保持静音。</summary>
    [Fact]
    public void Mix_StereoInputIntoFivePointOne_LeavesRearChannelsSilent()
    {
        using var mixer = new AudioMixer(new MixerSettings { Channels = 6, SampleFormat = SampleFormat.F32 });
        mixer.CreateChannel("stereo").Submit(FrameBytes.F32Frame(48000, 2, 0.5f, 0.25f));

        var frame = mixer.Mix(1);

        FrameBytes.ReadF32(frame.Data.Span).Should().Equal(0.5f, 0.25f, 0f, 0f, 0f, 0f);
    }

    /// <summary>
    /// 上混音到非 5.1 目标时，超出输入声道数的目标声道重复最后一个输入声道。
    /// </summary>
    /// <remarks>这不是理想的声场映射，但它是当前实现的确定语义——用例把它钉住，
    /// 使日后改动映射必须显式变更本用例。</remarks>
    [Fact]
    public void Mix_StereoIntoQuad_RepeatsLastInputChannel()
    {
        using var mixer = new AudioMixer(new MixerSettings { Channels = 4, SampleFormat = SampleFormat.F32 });
        mixer.CreateChannel("stereo").Submit(FrameBytes.F32Frame(48000, 2, 0.5f, 0.25f));

        var frame = mixer.Mix(1);

        FrameBytes.ReadF32(frame.Data.Span).Should().Equal(0.5f, 0.25f, 0.25f, 0.25f);
    }

    /// <summary>
    /// 下混音到不能整除的声道数时，按整数分组的余数声道被丢弃。
    /// </summary>
    /// <remarks>
    /// 3 声道进 2 声道时分组大小为 1，第三个声道不参与任何输出声道。
    /// 这是实现按整数除法的直接后果；用例记录它，避免「第三声道凭空消失」被当成偶发杂音。
    /// </remarks>
    [Fact]
    public void Mix_ThreeChannelsIntoTwo_DropsRemainderChannel()
    {
        using var mixer = new AudioMixer(new MixerSettings { Channels = 2, SampleFormat = SampleFormat.F32 });
        mixer.CreateChannel("three").Submit(FrameBytes.F32Frame(48000, 3, 0.1f, 0.2f, 0.9f));

        var frame = mixer.Mix(1);

        FrameBytes.ReadF32(frame.Data.Span).Should().Equal(0.1f, 0.2f);
    }

    /// <summary>通道音量在叠加前作用于该通道，不改变其它通道。</summary>
    [Fact]
    public void Mix_ChannelVolume_ScalesOnlyThatChannel()
    {
        using var mixer = new AudioMixer(new MixerSettings { Channels = 1, SampleFormat = SampleFormat.F32 });
        var loud = mixer.CreateChannel("loud");
        var quiet = mixer.CreateChannel("quiet");
        quiet.Volume = 0.5f;
        loud.Submit(FrameBytes.F32Frame(48000, 1, 1f));
        quiet.Submit(FrameBytes.F32Frame(48000, 1, 1f));

        var frame = mixer.Mix(1);

        FrameBytes.ReadF32(frame.Data.Span).Should().Equal(1f);
    }

    /// <summary>静音通道完全不参与叠加，而不是以零音量叠加。</summary>
    [Fact]
    public void Mix_MutedChannel_ContributesNothing()
    {
        using var mixer = new AudioMixer(new MixerSettings { Channels = 1, SampleFormat = SampleFormat.F32 });
        var muted = mixer.CreateChannel("muted");
        muted.IsMuted = true;
        muted.Submit(FrameBytes.F32Frame(48000, 1, 0.75f));

        var frame = mixer.Mix(1);

        FrameBytes.ReadF32(frame.Data.Span).Should().Equal(0f);
    }

    /// <summary>停用的通道不参与叠加，重新激活后恢复。</summary>
    [Fact]
    public void Mix_InactiveChannel_ContributesNothingUntilReactivated()
    {
        using var mixer = new AudioMixer(new MixerSettings { Channels = 1, SampleFormat = SampleFormat.F32 });
        var channel = mixer.CreateChannel("chan");
        channel.Submit(FrameBytes.F32Frame(48000, 1, 0.5f));
        channel.Deactivate();
        mixer.Mix(1).Data.Length.Should().Be(4);

        channel.Submit(FrameBytes.F32Frame(48000, 1, 0.5f));
        mixer.Mix(1).Data.Length.Should().Be(4);

        channel.Activate();
        channel.Submit(FrameBytes.F32Frame(48000, 1, 0.5f));
        FrameBytes.ReadF32(mixer.Mix(1).Data.Span).Should().Equal(0.5f);
    }

    /// <summary>总音量在叠加之后统一作用于混音结果。</summary>
    [Fact]
    public void Mix_MasterVolume_ScalesFinalMix()
    {
        using var mixer = new AudioMixer(new MixerSettings { Channels = 1, SampleFormat = SampleFormat.F32 });
        mixer.MasterVolume = 0.5f;
        mixer.CreateChannel("a").Submit(FrameBytes.F32Frame(48000, 1, 0.5f));

        var frame = mixer.Mix(1);

        FrameBytes.ReadF32(frame.Data.Span).Should().Equal(0.25f);
    }

    /// <summary>总音量越界时被钳制在 [0,1]，不会放大出噪声。</summary>
    [Theory]
    [InlineData(2f, 1f)]
    [InlineData(-1f, 0f)]
    [InlineData(0.3f, 0.3f)]
    public void MasterVolume_OutOfRange_Clamps(float assigned, float expected)
    {
        using var mixer = new AudioMixer(new MixerSettings());

        mixer.MasterVolume = assigned;

        mixer.MasterVolume.Should().Be(expected);
    }

    /// <summary>没有任何通道时输出纯静音，帧结构仍然完整。</summary>
    [Fact]
    public void Mix_NoChannels_ReturnsSilence()
    {
        using var mixer = new AudioMixer(new MixerSettings { Channels = 2, SampleFormat = SampleFormat.F32 });

        var frame = mixer.Mix(3);

        frame.FrameCount.Should().Be(3);
        frame.Channels.Should().Be(2);
        FrameBytes.ReadF32(frame.Data.Span).Should().Equal(0f, 0f, 0f, 0f, 0f, 0f);
    }

    /// <summary>零或负采样数在入口拒绝，避免产生零长帧穿过下游。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Mix_NonPositiveSampleCount_Throws(int sampleCount)
    {
        using var mixer = new AudioMixer(new MixerSettings());

        Action act = () => mixer.Mix(sampleCount);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    /// <summary>输出帧的时间戳与时长恒为零：混音器不知道时间轴，时间由管线赋值。</summary>
    [Fact]
    public void Mix_OutputFrame_HasZeroTiming()
    {
        using var mixer = new AudioMixer(new MixerSettings
        {
            SampleRate = 48000,
            Channels = 1,
            SampleFormat = SampleFormat.F32,
        });
        mixer.CreateChannel("a").Submit(FrameBytes.F32Frame(48000, 1, 0.1f));

        var frame = mixer.Mix(1);

        frame.Timestamp.Should().Be(TimeSpan.Zero);
        frame.Duration.Should().Be(TimeSpan.Zero);
        frame.SampleRate.Should().Be(48000);
    }

    /// <summary>输出采样格式跟随混音设置，S16 设置产出每采样两字节。</summary>
    /// <remarks>编码乘 32767 后截断，0.5 得 16383、-0.5 得 -16383（不是对称的 ±16384）。</remarks>
    [Fact]
    public void Mix_S16Settings_ProducesTwoBytesPerSample()
    {
        using var mixer = new AudioMixer(new MixerSettings { Channels = 2, SampleFormat = SampleFormat.S16 });
        mixer.CreateChannel("a").Submit(FrameBytes.F32Frame(48000, 2, 0.5f, -0.5f, 0.5f, -0.5f));

        var frame = mixer.Mix(2);

        frame.SampleFormat.Should().Be(SampleFormat.S16);
        frame.Data.Length.Should().Be(8);
        FrameBytes.ReadS16(frame.Data.Span).Should().Equal(16383, -16383, 16383, -16383);
    }

    /// <summary>通道不足请求采样数时只贡献已有部分，其余位置保持静音。</summary>
    [Fact]
    public void Mix_ChannelHasFewerSamples_PadsWithSilence()
    {
        using var mixer = new AudioMixer(new MixerSettings { Channels = 1, SampleFormat = SampleFormat.F32 });
        mixer.CreateChannel("short").Submit(FrameBytes.F32Frame(48000, 1, 0.5f));

        var frame = mixer.Mix(3);

        FrameBytes.ReadF32(frame.Data.Span).Should().Equal(0.5f, 0f, 0f);
    }

    /// <summary>移除通道后其残留采样不再参与混音。</summary>
    [Fact]
    public void RemoveChannel_StopsContribution()
    {
        using var mixer = new AudioMixer(new MixerSettings { Channels = 1, SampleFormat = SampleFormat.F32 });
        var channel = mixer.CreateChannel("a");
        channel.Submit(FrameBytes.F32Frame(48000, 1, 0.5f));
        mixer.RemoveChannel(channel);

        FrameBytes.ReadF32(mixer.Mix(1).Data.Span).Should().Equal(0f);
        mixer.Channels.Should().BeEmpty();
    }

    /// <summary>清空只清缓冲区，通道本身仍留在表里可继续投递。</summary>
    /// <remarks>移除通道是 <see cref="AudioMixer.RemoveChannel"/> 的职责，两者不重叠。</remarks>
    [Fact]
    public void ClearAll_ClearsBuffersButKeepsChannels()
    {
        using var mixer = new AudioMixer(new MixerSettings { Channels = 1, SampleFormat = SampleFormat.F32 });
        mixer.CreateChannel("a").Submit(FrameBytes.F32Frame(48000, 1, 0.5f));
        mixer.CreateChannel("b");

        mixer.ClearAll();

        mixer.Channels.Should().HaveCount(2);
        FrameBytes.ReadF32(mixer.Mix(1).Data.Span).Should().Equal(0f);
    }

    /// <summary>创建通道时名称为空引用直接拒绝。</summary>
    [Fact]
    public void CreateChannel_NullName_Throws()
    {
        using var mixer = new AudioMixer(new MixerSettings());

        Action act = () => mixer.CreateChannel(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    /// <summary>创建通道后可按名称与顺序取回。</summary>
    [Fact]
    public void CreateChannel_AppendsToChannelList()
    {
        using var mixer = new AudioMixer(new MixerSettings());

        mixer.CreateChannel("first");
        mixer.CreateChannel("second");

        mixer.Channels.Select(c => c.Name).Should().Equal("first", "second");
    }
}
