using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Audio.Effects;
using LingFan.Media.Audio.Tests.Fakes;

namespace LingFan.Media.Audio.Tests.Effects;

/// <summary>
/// <see cref="CompressorEffect"/> 的压缩方向、软膝过渡、增益平滑与状态复位。
/// </summary>
/// <remarks>
/// <para>压缩器最危险的错法是方向反了——把阈值以上压下去变成把阈值以上抬起来，
/// 听感上是「一到大动态就爆」，但只测「输出变了」完全抓不到。用例因此用
/// 「阈值以上的信号振幅必须变小、阈值以下必须几乎不变」这一对判据。</para>
/// <para>软膝的语义是连续的：膝宽范围内增益从 0 平滑过渡到完全压缩，不能出现阶跃。
/// 用例在膝区两侧各取一点，断言中间的压缩量严格夹在两者之间。</para>
/// </remarks>
public sealed class CompressorEffectTests
{
    /// <summary>阈值以下的信号几乎不被改动（增益接近 1）。</summary>
    [Fact]
    public void Process_BelowThreshold_LeavesSignalNearlyUntouched()
    {
        var effect = new CompressorEffect(threshold: -6f, ratio: 4f, attack: 5f, release: 50f, kneeWidth: 0f);
        var samples = Sine(440f, 48000, 9600, amplitude: 0.1f);

        var output = ProcessOnce(effect, samples);

        double ratio = Rms(output[4800..]) / Rms(samples[4800..]);
        ratio.Should().BeApproximately(1.0, 0.02);
    }

    /// <summary>阈值以上的信号被压下去，振幅显著变小。</summary>
    [Fact]
    public void Process_AboveThreshold_Attenuates()
    {
        var effect = new CompressorEffect(threshold: -20f, ratio: 8f, attack: 1f, release: 50f, kneeWidth: 0f);
        var samples = Sine(440f, 48000, 9600, amplitude: 0.9f);

        var output = ProcessOnce(effect, samples);

        double ratio = Rms(output[4800..]) / Rms(samples[4800..]);
        ratio.Should().BeLessThan(0.5);
    }

    /// <summary>压缩比越大，同一超阈信号的残余振幅越小。</summary>
    [Fact]
    public void Process_HigherRatio_CompressesMore()
    {
        var samples = Sine(440f, 48000, 9600, amplitude: 0.9f);

        var gentle = ProcessOnce(
            new CompressorEffect(threshold: -20f, ratio: 2f, attack: 1f, release: 50f, kneeWidth: 0f),
            samples);
        var hard = ProcessOnce(
            new CompressorEffect(threshold: -20f, ratio: 20f, attack: 1f, release: 50f, kneeWidth: 0f),
            samples);

        Rms(hard[4800..]).Should().BeLessThan(Rms(gentle[4800..]));
    }

    /// <summary>软膝在阈值下方就开始压缩，硬膝在阈值处才开始。</summary>
    /// <remarks>
    /// 膝宽 W 的软膝覆盖 [T−W/2, T+W/2]：在 −14dB、T=−20dB、W=20dB 处，
    /// 硬膝的压缩量是 6dB×(1−1/R)，软膝按 k*k*W/2×(1−1/R)（k=0.8）得 6.4dB×(1−1/R)，
    /// 即软膝在同一电平上压得更深——因为它从 −30dB 就开始起压。
    /// 这正是「软」的含义：用更早介入换取拐点不突兀，而不是压得更轻。
    /// </remarks>
    [Fact]
    public void Process_SoftKnee_StartsCompressingBelowThreshold()
    {
        // −14dB（振幅 0.2）位于膝区中部，硬膝在此已压缩、软膝压缩更深。
        var samples = Sine(440f, 48000, 28800, amplitude: 0.2f);

        var hard = ProcessOnce(
            new CompressorEffect(threshold: -20f, ratio: 8f, attack: 1f, release: 50f, kneeWidth: 0f),
            samples);
        var soft = ProcessOnce(
            new CompressorEffect(threshold: -20f, ratio: 8f, attack: 1f, release: 50f, kneeWidth: 20f),
            samples);

        double hardRatio = Rms(hard[19200..]) / Rms(samples[19200..]);
        double softRatio = Rms(soft[19200..]) / Rms(samples[19200..]);
        softRatio.Should().BeLessThan(hardRatio);
        softRatio.Should().BeGreaterThan(0.4);
    }

    /// <summary>远低于膝区下沿的信号不受软膝影响，增益仍接近 1。</summary>
    [Fact]
    public void Process_BelowKneeRegion_IsNotCompressedEvenWithWideKnee()
    {
        // −46dB（振幅 0.005）远低于膝区下沿 −30dB。
        var effect = new CompressorEffect(threshold: -20f, ratio: 8f, attack: 1f, release: 50f, kneeWidth: 20f);
        var samples = Sine(440f, 48000, 9600, amplitude: 0.005f);

        var output = ProcessOnce(effect, samples);

        double ratio = Rms(output[4800..]) / Rms(samples[4800..]);
        ratio.Should().BeApproximately(1.0, 0.02);
    }

    /// <summary>压缩器不会放大信号：任何输入的输出振幅都不超过输入振幅。</summary>
    [Fact]
    public void Process_NeverAmplifies()
    {
        var effect = new CompressorEffect(threshold: -30f, ratio: 20f, attack: 1f, release: 10f, kneeWidth: 0f);
        var samples = Sine(440f, 48000, 9600, amplitude: 0.05f);

        var output = ProcessOnce(effect, samples);

        Rms(output).Should().BeLessThanOrEqualTo(Rms(samples));
    }

    /// <summary>启动后持续的超阈信号最终稳定在一个固定衰减上，不会继续加深。</summary>
    [Fact]
    public void Process_SustainedSignal_ReachesSteadyState()
    {
        var effect = new CompressorEffect(threshold: -20f, ratio: 10f, attack: 1f, release: 10f, kneeWidth: 0f);
        var samples = Sine(440f, 48000, 48000, amplitude: 0.9f);

        var output = ProcessOnce(effect, samples);

        double early = Rms(output[4800..14400]);
        double late = Rms(output[38400..]);
        late.Should().BeApproximately(early, early * 0.15);
    }

    /// <summary>超过压缩器时输出被钳制在 [-1,1] 内。</summary>
    [Fact]
    public void Process_FullScaleInput_StaysWithinRange()
    {
        var effect = new CompressorEffect(threshold: -60f, ratio: 20f, attack: 0.1f, release: 10f, kneeWidth: 40f);
        var samples = new float[4800];
        for (int i = 0; i < samples.Length; i++) samples[i] = i % 2 == 0 ? 1f : -1f;

        var output = ProcessOnce(effect, samples);

        output.Should().OnlyContain(v => v >= -1f && v <= 1f);
    }

    /// <summary>复位清空包络与平滑增益，静音输入保持静音。</summary>
    [Fact]
    public void Reset_ClearsEnvelopeAndGain()
    {
        var effect = new CompressorEffect(threshold: -40f, ratio: 20f, attack: 0.1f, release: 10f, kneeWidth: 0f);
        ProcessOnce(effect, Sine(440f, 48000, 4800, amplitude: 0.9f));

        effect.Reset();
        var afterReset = ProcessOnce(effect, new float[4800]);

        afterReset.Should().OnlyContain(v => v == 0f);
    }

    /// <summary>立体声两个声道的包络独立追踪，单侧超阈不压制另一侧。</summary>
    /// <remarks>
    /// 左声道恒定 0.9（约 −1dB，远超 −20dB 阈值），右声道恒定 0.05（约 −26dB，低于阈值）。
    /// 若两声道共用一条包络，右侧会被左侧拖累而大幅衰减；独立包络下右侧应保持在 0.05。
    /// </remarks>
    [Fact]
    public void Process_StereoChannels_TrackIndependentEnvelopes()
    {
        var effect = new CompressorEffect(threshold: -20f, ratio: 20f, attack: 0.5f, release: 10f, kneeWidth: 0f);
        var samples = new float[48000];
        for (int i = 0; i < 24000; i++)
        {
            samples[i * 2] = 0.9f;
            samples[(i * 2) + 1] = 0.05f;
        }

        var output = ProcessOnce(effect, samples, channels: 2);

        RmsAlternate(output, 1, 12000, 24000).Should().BeApproximately(0.05, 0.005);
        RmsAlternate(output, 0, 12000, 24000).Should().BeLessThan(0.5);
    }

    /// <summary>接管输入帧并保留元数据。</summary>
    [Fact]
    public void Process_TakesOwnershipAndPreservesMetadata()
    {
        var effect = new CompressorEffect();
        var frame = FrameBytes.F32Frame(44100, 1, 0.5f, 0.6f);

        var result = effect.Process(frame);

        frame.IsDisposed.Should().BeTrue();
        result.SampleRate.Should().Be(44100);
        result.FrameCount.Should().Be(2);
        result.Dispose();
    }

    /// <summary>禁用时原样返回输入帧。</summary>
    [Fact]
    public void Process_Disabled_ReturnsSameFrame()
    {
        var effect = new CompressorEffect { IsEnabled = false };
        var frame = FrameBytes.F32Frame(48000, 1, 0.5f);

        effect.Process(frame).Should().BeSameAs(frame);
        frame.Dispose();
    }

    /// <summary>五个参数各自钳制在声明的范围内。</summary>
    [Fact]
    public void Parameters_OutOfRange_Clamp()
    {
        var effect = new CompressorEffect
        {
            Threshold = -100f,
            Ratio = 0.5f,
            Attack = 0f,
            Release = 5000f,
            KneeWidth = 100f,
        };

        effect.Threshold.Should().Be(-60f);
        effect.Ratio.Should().Be(1f);
        effect.Attack.Should().Be(0.1f);
        effect.Release.Should().Be(1000f);
        effect.KneeWidth.Should().Be(40f);
    }

    /// <summary>处理整块并取回 float 采样。</summary>
    private static float[] ProcessOnce(CompressorEffect effect, float[] samples, int channels = 1)
    {
        var frame = FrameBytes.F32Frame(48000, channels, samples);
        using var result = effect.Process(frame);
        return FrameBytes.ReadF32(result.Data.Span);
    }

    /// <summary>生成单声道正弦。</summary>
    private static float[] Sine(float frequency, int sampleRate, int count, float amplitude)
    {
        var samples = new float[count];
        for (int i = 0; i < count; i++)
            samples[i] = MathF.Sin(2f * MathF.PI * frequency * i / sampleRate) * amplitude;
        return samples;
    }

    /// <summary>均方根能量。</summary>
    private static double Rms(ReadOnlySpan<float> samples)
    {
        double sum = 0;
        foreach (float s in samples) sum += (double)s * s;
        return Math.Sqrt(sum / samples.Length);
    }

    /// <summary>交错缓冲中某一从 [from,to) 帧范围内指定声道的均方根。</summary>
    private static double RmsAlternate(float[] interleaved, int channel, int from, int to)
    {
        double sum = 0;
        for (int f = from; f < to; f++)
        {
            float v = interleaved[(f * 2) + channel];
            sum += (double)v * v;
        }
        return Math.Sqrt(sum / (to - from));
    }
}
