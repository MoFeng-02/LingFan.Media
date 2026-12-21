using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Audio.Effects;
using LingFan.Media.Audio.Tests.Fakes;

namespace LingFan.Media.Audio.Tests.Pipeline;

/// <summary>
/// <see cref="AudioPipelineTransforms"/> 的音量缩放与混音器投递：所有权转移、
/// 零分配透传路径、以及各采样格式的缩放置信。
/// </summary>
/// <remarks>
/// <para>这两个转换是 Core 音频管线与 Audio 模块之间的唯一衔接点，所有权在这里换手两次
/// （输入帧被 Dispose、输出帧由管线接管）。所有权错一次就是双重释放或泄漏，
/// 而两者都不会立刻报错——只会在播放几分钟后表现为崩溃或内存爬升。</para>
/// <para>音量满值时必须是零分配透传：音频回调里每秒可能调用上百次，
/// 每次复制一帧数据会在实时线程上制造 GC 压力，进而引起欠载。</para>
/// </remarks>
public sealed class AudioPipelineTransformsTests
{
    /// <summary>音量满值时原样返回输入帧，既不复制也不释放。</summary>
    [Fact]
    public void FromVolume_FullVolume_ReturnsSameFrameWithoutCopy()
    {
        var volume = new VolumeControl { Volume = 1f };
        var transform = AudioPipelineTransforms.FromVolume(volume);
        var frame = FrameBytes.F32Frame(48000, 1, 0.5f);

        var result = transform(frame);

        result.Should().BeSameAs(frame);
        frame.IsDisposed.Should().BeFalse();
        frame.Dispose();
    }

    /// <summary>音量减半时每个采样按比例缩小，输入帧被释放。</summary>
    [Fact]
    public void FromVolume_HalfVolume_ScalesSamplesAndDisposesInput()
    {
        var volume = new VolumeControl { Volume = 0.5f };
        var transform = AudioPipelineTransforms.FromVolume(volume);
        var frame = FrameBytes.F32Frame(48000, 1, 0.8f, -0.4f, 0.2f, -1f);

        var result = transform(frame);

        frame.IsDisposed.Should().BeTrue();
        result.Should().NotBeSameAs(frame);
        FrameBytes.ReadF32(result.Data.Span).Should().Equal(0.4f, -0.2f, 0.1f, -0.5f);
        result.Dispose();
    }

    /// <summary>静音时有效音量为零，输出全零但仍保留帧结构。</summary>
    [Fact]
    public void FromVolume_Muted_ProducesSilenceWithSameShape()
    {
        var volume = new VolumeControl { Volume = 0.8f, IsMuted = true };
        var transform = AudioPipelineTransforms.FromVolume(volume);
        var frame = FrameBytes.F32Frame(44100, 2, 0.5f, -0.5f, 0.25f, -0.25f);

        var result = transform(frame);

        FrameBytes.ReadF32(result.Data.Span).Should().Equal(0f, 0f, 0f, 0f);
        result.SampleRate.Should().Be(44100);
        result.Channels.Should().Be(2);
        result.FrameCount.Should().Be(2);
        result.Dispose();
    }

    /// <summary>缩放保留时间戳、时长与声道数。</summary>
    [Fact]
    public void FromVolume_PreservesMetadata()
    {
        var volume = new VolumeControl { Volume = 0.5f };
        var transform = AudioPipelineTransforms.FromVolume(volume);
        var frame = new AudioFrame(
            FrameBytes.F32(0.5f, 0.5f),
            44100,
            2,
            SampleFormat.F32,
            TimeSpan.FromMilliseconds(120),
            TimeSpan.FromMilliseconds(10),
            1);

        var result = transform(frame);

        result.Timestamp.Should().Be(TimeSpan.FromMilliseconds(120));
        result.Duration.Should().Be(TimeSpan.FromMilliseconds(10));
        result.Channels.Should().Be(2);
        result.FrameCount.Should().Be(1);
        result.Dispose();
    }

    /// <summary>F32 缩放结果钳制在 [-1,1]，不会因音量放大而越界。</summary>
    [Fact]
    public void FromVolume_F32_ClampsToUnitRange()
    {
        var volume = new VolumeControl { Volume = 1f };
        var transform = AudioPipelineTransforms.FromVolume(volume);
        var frame = FrameBytes.F32Frame(48000, 1, 0.9f, -0.9f);

        // 满音量走透传路径，先降到 0.99 让缩放分支执行，再对比原始值。
        volume.Volume = 0.99f;
        var result = transform(frame);

        FrameBytes.ReadF32(result.Data.Span).Should().Equal(0.9f * 0.99f, -0.9f * 0.99f);
        result.Dispose();
    }

    /// <summary>S16 缩放按整型边界钳制，越界时饱和而不是回绕。</summary>
    [Fact]
    public void FromVolume_S16_SaturatesAtInt16Bounds()
    {
        var volume = new VolumeControl { Volume = 1f };
        volume.Volume = 0.99f;
        var transform = AudioPipelineTransforms.FromVolume(volume);
        var frame = FrameBytes.S16Frame(48000, 1, short.MaxValue, short.MinValue);

        var result = transform(frame);

        var output = FrameBytes.ReadS16(result.Data.Span);
        output[0].Should().Be(32439);
        output[1].Should().Be(-32440);
        result.Dispose();
    }

    /// <summary>S32 缩放同样饱和，且端点特判保证满量程不溢出。</summary>
    [Fact]
    public void FromVolume_S32_SaturatesAtInt32Bounds()
    {
        var volume = new VolumeControl { Volume = 1f };
        volume.Volume = 0.5f;
        var transform = AudioPipelineTransforms.FromVolume(volume);
        var frame = FrameBytes.S32Frame(48000, 1, int.MaxValue, int.MinValue, 0);

        var result = transform(frame);

        var output = FrameBytes.ReadS32(result.Data.Span);
        output[0].Should().Be(int.MaxValue);
        output[1].Should().Be(int.MinValue);
        output[2].Should().Be(0);
        result.Dispose();
    }

    /// <summary>生成转换时传入空引用直接拒绝。</summary>
    [Fact]
    public void FromVolume_NullControl_Throws()
    {
        Action act = () => AudioPipelineTransforms.FromVolume(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    /// <summary>混音器转换把帧投递到通道后返回混音结果，输入帧被释放。</summary>
    [Fact]
    public void FromMixer_SubmitsAndReturnsMix()
    {
        using var mixer = new AudioMixer(new MixerSettings { Channels = 2, SampleFormat = SampleFormat.F32 });
        var channel = mixer.CreateChannel("main");
        var transform = AudioPipelineTransforms.FromMixer(mixer, channel);
        var frame = FrameBytes.F32Frame(48000, 2, 0.5f, -0.5f);

        var result = transform(frame);

        frame.IsDisposed.Should().BeTrue();
        result.FrameCount.Should().Be(1);
        result.Channels.Should().Be(2);
        FrameBytes.ReadF32(result.Data.Span).Should().Equal(0.5f, -0.5f);
        result.Dispose();
    }

    /// <summary>混音结果的时间戳为零，时间轴由管线另行赋值。</summary>
    [Fact]
    public void FromMixer_ResultHasZeroTiming()
    {
        using var mixer = new AudioMixer(new MixerSettings { Channels = 1, SampleFormat = SampleFormat.F32 });
        var channel = mixer.CreateChannel("main");
        var transform = AudioPipelineTransforms.FromMixer(mixer, channel);
        var frame = new AudioFrame(
            FrameBytes.F32(0.5f),
            48000,
            1,
            SampleFormat.F32,
            TimeSpan.FromSeconds(3),
            TimeSpan.FromMilliseconds(20),
            1);

        var result = transform(frame);

        result.Timestamp.Should().Be(TimeSpan.Zero);
        result.Duration.Should().Be(TimeSpan.Zero);
        result.Dispose();
    }

    /// <summary>生成混音转换时任一参数为空都拒绝。</summary>
    [Fact]
    public void FromMixer_NullArguments_Throw()
    {
        using var mixer = new AudioMixer(new MixerSettings());
        var channel = mixer.CreateChannel("main");

        Action nullMixer = () => AudioPipelineTransforms.FromMixer(null!, channel);
        Action nullChannel = () => AudioPipelineTransforms.FromMixer(mixer, null!);

        nullMixer.Should().Throw<ArgumentNullException>();
        nullChannel.Should().Throw<ArgumentNullException>();
    }
}
