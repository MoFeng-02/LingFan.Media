using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Audio.Effects;
using LingFan.Media.Audio.Tests.Fakes;

namespace LingFan.Media.Audio.Tests.Effects;

/// <summary>
/// <see cref="ReverbEffect"/> 的干湿混合、尾音衰减与状态复位。
/// </summary>
/// <remarks>
/// <para>混响是延迟线网络，最典型的错法有两个：反馈系数算错导致尾音永不衰减
/// （听起来像自激啸叫），以及状态没清干净导致下一段音频开头带着上段的残响。
/// 因此用例盯住三件事——干声必须严格可听、湿声必须有尾且必须衰减、复位后必须彻底静音。</para>
/// <para>恒等性只在 Wet=0 且 PreDelay=0 时成立：湿声路径上的预延迟不会影响干声，
/// 但既然 Wet=0 时湿声完全不参与混合，预延迟取任何值都不改变输出。
/// 用例按最容易出错的口径取 PreDelay=0。</para>
/// </remarks>
public sealed class ReverbEffectTests
{
    /// <summary>Wet=0 时输出为干声，在舍入误差内与输入相同。</summary>
    [Fact]
    public void Process_ZeroWet_IsDrySignal()
    {
        var effect = new ReverbEffect(reverbTime: 2f, wet: 0f, preDelay: 0f);
        var samples = Sine(440f, 48000, 1024);

        var output = ProcessOnce(effect, samples);

        output.Should().HaveCount(samples.Length);
        for (int i = 0; i < samples.Length; i++)
            output[i].Should().BeApproximately(samples[i], 1e-5f);
    }

    /// <summary>Wet=1 时冲激之后仍有能量，证明延迟线确实在回放尾音。</summary>
    [Fact]
    public void Process_FullWet_ProducesTailAfterImpulse()
    {
        var effect = new ReverbEffect(reverbTime: 3f, wet: 1f, preDelay: 0f);
        var impulse = new float[4800];
        impulse[0] = 1f;

        var output = ProcessOnce(effect, impulse);

        output[2000..].Should().Contain(v => MathF.Abs(v) > 1e-4f);
    }

    /// <summary>尾音随时间衰减：后段的能量显著低于前段。</summary>
    [Fact]
    public void Process_Tail_DecaysOverTime()
    {
        var effect = new ReverbEffect(reverbTime: 1f, wet: 1f, preDelay: 0f);
        var impulse = new float[24000];
        impulse[0] = 1f;

        var output = ProcessOnce(effect, impulse);

        double early = Rms(output[1000..6000]);
        double late = Rms(output[18000..24000]);
        late.Should().BeLessThan(early);
    }

    /// <summary>混响时间越长，同一时刻的尾音能量越大。</summary>
    [Fact]
    public void Process_LongerReverbTime_HoldsMoreEnergy()
    {
        var impulse = new float[24000];
        impulse[0] = 1f;

        var shortTail = ProcessOnce(new ReverbEffect(reverbTime: 0.2f, wet: 1f, preDelay: 0f), impulse);
        var longTail = ProcessOnce(new ReverbEffect(reverbTime: 9f, wet: 1f, preDelay: 0f), impulse);

        Rms(longTail[10000..20000]).Should().BeGreaterThan(Rms(shortTail[10000..20000]));
    }

    /// <summary>静音输入产出静音输出（无自激、无直流偏移）。</summary>
    [Fact]
    public void Process_SilentInput_StaysSilent()
    {
        var effect = new ReverbEffect(reverbTime: 5f, wet: 1f, preDelay: 20f);

        var output = ProcessOnce(effect, new float[4800]);

        output.Should().OnlyContain(v => v == 0f);
    }

    /// <summary>输出被钳制在 [-1,1]，满量程输入不会越界。</summary>
    /// <remarks>
    /// 四路并联 comb 若不归一化，冲激响应叠加后可达输入的 4 倍以上。
    /// 效果器本身不做末级限幅——它只保证并联支路求平均后不放大；
    /// 真正的越界防护在下游的混音与编码环节。
    /// </remarks>
    [Fact]
    public void Process_FullScaleInput_StaysWithinRange()
    {
        var effect = new ReverbEffect(reverbTime: 10f, wet: 1f, preDelay: 0f);
        var samples = new float[4800];
        for (int i = 0; i < samples.Length; i++) samples[i] = i % 2 == 0 ? 1f : -1f;

        var output = ProcessOnce(effect, samples);

        output.Should().OnlyContain(v => v >= -1f && v <= 1f);
    }

    /// <summary>
    /// 参数越界时钳制在声明的范围内。
    /// </summary>
    /// <remarks>混响时间下限是 0.1 秒（不是 0）：反馈为 0 的 comb 不是混响而是纯延迟。</remarks>
    [Theory]
    [InlineData(0f, 0.1f)]
    [InlineData(20f, 10f)]
    [InlineData(3f, 3f)]
    public void ReverbTime_OutOfRange_Clamps(float assigned, float expected)
    {
        var effect = new ReverbEffect { ReverbTime = assigned };

        effect.ReverbTime.Should().Be(expected);
    }

    /// <summary>湿度与预延迟分别钳制到 [0,1] 与 [0,200] 毫秒。</summary>
    [Fact]
    public void WetAndPreDelay_OutOfRange_Clamp()
    {
        var effect = new ReverbEffect { Wet = 5f, PreDelay = 500f };
        effect.Wet.Should().Be(1f);
        effect.PreDelay.Should().Be(200f);

        effect.Wet = -1f;
        effect.PreDelay = -5f;
        effect.Wet.Should().Be(0f);
        effect.PreDelay.Should().Be(0f);
    }

    /// <summary>复位后延迟线清空，静音输入仍为静音。</summary>
    [Fact]
    public void Reset_ClearsDelayLines()
    {
        var effect = new ReverbEffect(reverbTime: 8f, wet: 1f, preDelay: 0f);
        var impulse = new float[4800];
        impulse[0] = 1f;
        ProcessOnce(effect, impulse);

        effect.Reset();
        var afterReset = ProcessOnce(effect, new float[4800]);

        afterReset.Should().OnlyContain(v => v == 0f);
    }

    /// <summary>未复位时残留尾音会渗入下一段，作为上一条用例的对照。</summary>
    [Fact]
    public void WithoutReset_TailBleedsIntoNextBlock()
    {
        var effect = new ReverbEffect(reverbTime: 8f, wet: 1f, preDelay: 0f);
        var impulse = new float[4800];
        impulse[0] = 1f;
        ProcessOnce(effect, impulse);

        var next = ProcessOnce(effect, new float[4800]);

        next.Should().Contain(v => MathF.Abs(v) > 1e-5f);
    }

    /// <summary>立体声两个声道各自持有延迟线，左声道冲激不会串到右声道输出。</summary>
    [Fact]
    public void Process_StereoChannels_KeepIndependentDelayLines()
    {
        var effect = new ReverbEffect(reverbTime: 2f, wet: 1f, preDelay: 0f);
        var samples = new float[9600];
        for (int i = 0; i < 4800; i++) samples[i * 2] = i == 0 ? 1f : 0f;

        var output = ProcessOnce(effect, samples, channels: 2);

        double leftEnergy = 0, rightEnergy = 0;
        for (int i = 2000; i < 4000; i++)
        {
            leftEnergy += output[i * 2] * output[i * 2];
            rightEnergy += output[(i * 2) + 1] * output[(i * 2) + 1];
        }
        rightEnergy.Should().Be(0);
        leftEnergy.Should().BeGreaterThan(0);
    }

    /// <summary>处理时接管输入帧并保留元数据。</summary>
    [Fact]
    public void Process_TakesOwnershipAndPreservesMetadata()
    {
        var effect = new ReverbEffect(wet: 0.5f);
        var frame = FrameBytes.F32Frame(44100, 2, 0.1f, -0.1f);

        var result = effect.Process(frame);

        frame.IsDisposed.Should().BeTrue();
        result.Should().NotBeSameAs(frame);
        result.SampleRate.Should().Be(44100);
        result.Channels.Should().Be(2);
        result.FrameCount.Should().Be(1);
        result.Dispose();
    }

    /// <summary>禁用时原样返回输入帧。</summary>
    [Fact]
    public void Process_Disabled_ReturnsSameFrame()
    {
        var effect = new ReverbEffect { IsEnabled = false };
        var frame = FrameBytes.F32Frame(48000, 1, 0.5f);

        effect.Process(frame).Should().BeSameAs(frame);
        frame.Dispose();
    }

    /// <summary>处理整块并取回 float 采样。</summary>
    private static float[] ProcessOnce(ReverbEffect effect, float[] samples, int channels = 1)
    {
        var frame = FrameBytes.F32Frame(48000, channels, samples);
        using var result = effect.Process(frame);
        return FrameBytes.ReadF32(result.Data.Span);
    }

    /// <summary>生成单声道正弦。</summary>
    private static float[] Sine(float frequency, int sampleRate, int count)
    {
        var samples = new float[count];
        for (int i = 0; i < count; i++)
            samples[i] = MathF.Sin(2f * MathF.PI * frequency * i / sampleRate) * 0.25f;
        return samples;
    }

    /// <summary>均方根能量。</summary>
    private static double Rms(ReadOnlySpan<float> samples)
    {
        double sum = 0;
        foreach (float s in samples) sum += (double)s * s;
        return Math.Sqrt(sum / samples.Length);
    }
}
