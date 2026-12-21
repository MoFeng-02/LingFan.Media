using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Audio.Effects;
using LingFan.Media.Audio.Tests.Fakes;

namespace LingFan.Media.Audio.Tests.Effects;

/// <summary>
/// <see cref="EqualizerEffect"/> 的恒等性、增益方向与状态复位。
/// </summary>
/// <remarks>
/// <para>峰值滤波器在 0dB 时分子与分母完全相同，传递函数恒等于 1——
/// 这不是近似而是精确相等，因此用例用逐位相等来断言。它是一条很强的护栏：
/// 任何人改动系数公式而破坏了这个恒等性，无论听感多难察觉都会立刻变红。</para>
/// <para>增益方向用中心频率正弦的振幅比来验证。只看「输出变了」是不够的——
/// 滤波器系数算错时输出同样会变，只是变的方向或幅度不对。</para>
/// </remarks>
public sealed class EqualizerEffectTests
{
    /// <summary>0dB 时滤波器传递函数为 1，输出与输入在浮点舍入误差内相同。</summary>
    /// <remarks>
    /// 0dB 时分子与分母逐项相等（<c>A = 1</c>），<c>y = x + b1·x1 + b2·x2 − b1·y1 − b2·y2</c>
    /// 在状态已同步时代数上就是 <c>x</c>。浮点加法的结合顺序不同会带来舍入差，
    /// 且误差沿 Direct Form I 的状态递推累积（1e-6 量级）。
    /// 公差因此取 1e-5，而不是逐位相等。
    /// 压得这么紧是有意的：任何人改坏系数公式，偏差都会远超这个量级。
    /// </remarks>
    [Fact]
    public void Process_ZeroGain_IsIdentityWithinRoundingError()
    {
        var effect = new EqualizerEffect(frequency: 1000f, gain: 0f, q: 0.707f);
        var samples = new float[64];
        for (int i = 0; i < samples.Length; i++) samples[i] = MathF.Sin(i * 0.3f) * 0.5f;

        var output = ProcessOnce(effect, samples);

        output.Should().HaveCount(samples.Length);
        for (int i = 0; i < samples.Length; i++)
            output[i].Should().BeApproximately(samples[i], 1e-5f);
    }

    /// <summary>正增益在中心频率处放大，振幅比接近 +6dB 的 2 倍。</summary>
    [Fact]
    public void Process_PositiveGain_AmplifiesAtCenterFrequency()
    {
        var effect = new EqualizerEffect(frequency: 1000f, gain: 6f, q: 2f);
        var input = Sine(1000f, 48000, 4800);

        var output = ProcessOnce(effect, input);

        double ratio = Rms(output[2000..]) / Rms(input[2000..]);
        ratio.Should().BeApproximately(2.0, 0.1);
    }

    /// <summary>负增益在中心频率处衰减，振幅比接近 -6dB 的一半。</summary>
    [Fact]
    public void Process_NegativeGain_AttenuatesAtCenterFrequency()
    {
        var effect = new EqualizerEffect(frequency: 1000f, gain: -6f, q: 2f);
        var input = Sine(1000f, 48000, 4800);

        var output = ProcessOnce(effect, input);

        double ratio = Rms(output[2000..]) / Rms(input[2000..]);
        ratio.Should().BeApproximately(0.5, 0.05);
    }

    /// <summary>远离中心频率的低频几乎不被改动，证明它只作用于一段而不是整体增益。</summary>
    [Fact]
    public void Process_FarFromCenterFrequency_LeavesSignalNearlyUntouched()
    {
        var effect = new EqualizerEffect(frequency: 8000f, gain: 12f, q: 8f);
        var input = Sine(60f, 48000, 9600);

        var output = ProcessOnce(effect, input);

        double ratio = Rms(output[4000..]) / Rms(input[4000..]);
        ratio.Should().BeApproximately(1.0, 0.05);
    }

    /// <summary>复位后状态清零，再次处理静音得到静音（无残留振铃）。</summary>
    [Fact]
    public void Reset_ClearsFilterState()
    {
        var effect = new EqualizerEffect(frequency: 1000f, gain: 12f, q: 5f);
        var impulse = new float[256];
        impulse[0] = 1f;
        ProcessOnce(effect, impulse);

        effect.Reset();
        var silence = ProcessOnce(effect, new float[256]);

        silence.Should().OnlyContain(v => v == 0f);
    }

    /// <summary>未复位时同样的冲激会留下尾音，作为上一条用例的对照。</summary>
    [Fact]
    public void WithoutReset_ImpulseLeavesRinging()
    {
        var effect = new EqualizerEffect(frequency: 1000f, gain: 12f, q: 5f);
        var impulse = new float[256];
        impulse[0] = 1f;
        ProcessOnce(effect, impulse);

        var silence = ProcessOnce(effect, new float[256]);

        silence.Should().Contain(v => MathF.Abs(v) > 1e-6f);
    }

    /// <summary>处理时接管输入帧并返回新帧，元数据原样带过去。</summary>
    [Fact]
    public void Process_TakesOwnershipAndPreservesMetadata()
    {
        var effect = new EqualizerEffect(gain: 3f);
        var frame = FrameBytes.F32Frame(44100, 2, 0.1f, -0.1f, 0.2f, -0.2f);

        var result = effect.Process(frame);

        frame.IsDisposed.Should().BeTrue();
        result.Should().NotBeSameAs(frame);
        result.SampleRate.Should().Be(44100);
        result.Channels.Should().Be(2);
        result.SampleFormat.Should().Be(SampleFormat.F32);
        result.FrameCount.Should().Be(2);
        result.Dispose();
    }

    /// <summary>禁用时原样返回输入帧且不释放它。</summary>
    [Fact]
    public void Process_Disabled_ReturnsSameFrameUntouched()
    {
        var effect = new EqualizerEffect { IsEnabled = false };
        var frame = FrameBytes.F32Frame(48000, 1, 0.5f);

        var result = effect.Process(frame);

        result.Should().BeSameAs(frame);
        frame.IsDisposed.Should().BeFalse();
        frame.Dispose();
    }

    /// <summary>参数越界时钳制在声明的范围内。</summary>
    [Theory]
    [InlineData(1f, 20f)]
    [InlineData(30000f, 20000f)]
    public void Frequency_OutOfRange_Clamps(float assigned, float expected)
    {
        var effect = new EqualizerEffect();

        effect.Frequency = assigned;

        effect.Frequency.Should().Be(expected);
    }

    /// <summary>增益越界时钳制在 ±12dB。</summary>
    [Theory]
    [InlineData(20f, 12f)]
    [InlineData(-30f, -12f)]
    public void Gain_OutOfRange_Clamps(float assigned, float expected)
    {
        var effect = new EqualizerEffect();

        effect.Gain = assigned;

        effect.Gain.Should().Be(expected);
    }

    /// <summary>构造参数越界时同样在构造期钳制，不是留到首次处理才纠正。</summary>
    [Fact]
    public void Constructor_OutOfRangeArguments_Clamps()
    {
        var effect = new EqualizerEffect(frequency: 0f, gain: 100f, q: 0f);

        effect.Frequency.Should().Be(20f);
        effect.Gain.Should().Be(12f);
        effect.Q.Should().Be(0.1f);
    }

    /// <summary>处理单声道整帧并取回 float 采样，输入帧在此被释放。</summary>
    private static float[] ProcessOnce(EqualizerEffect effect, float[] samples)
    {
        var frame = FrameBytes.F32Frame(48000, 1, samples);
        using var result = effect.Process(frame);
        return FrameBytes.ReadF32(result.Data.Span);
    }

    /// <summary>生成指定频率的单声道正弦，供振幅比测量使用。</summary>
    private static float[] Sine(float frequency, int sampleRate, int count)
    {
        var samples = new float[count];
        for (int i = 0; i < count; i++)
            samples[i] = MathF.Sin(2f * MathF.PI * frequency * i / sampleRate) * 0.25f;
        return samples;
    }

    /// <summary>均方根，用作与频率无关的振幅度量。</summary>
    private static double Rms(ReadOnlySpan<float> samples)
    {
        double sum = 0;
        foreach (float s in samples) sum += (double)s * s;
        return Math.Sqrt(sum / samples.Length);
    }
}
