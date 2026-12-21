using AwesomeAssertions;
using LingFan.Media.Backends.FFmpeg.Audio;

namespace LingFan.Media.Backends.FFmpeg.Tests;

/// <summary>
/// 倍速分解不变量测试：atempo 单滤镜合法范围为 0.5~2.0，任意倍率须分解为若干落在该范围内的步，
/// 且各步之积等于原倍率（保证串联后总变速不变）。
/// </summary>
public sealed class TimeStretchTempoTests
{
    [Theory]
    [InlineData(1.0)]
    [InlineData(2.0)]
    [InlineData(4.0)]
    [InlineData(0.5)]
    [InlineData(0.25)]
    [InlineData(1.5)]
    [InlineData(3.0)]
    [InlineData(0.1)]
    [InlineData(8.0)]
    public void FactorTempo_StepsInRange_AndProductEqualsRate(double rate)
    {
        var steps = FFmpegAudioTimeStretch.FactorTempo(rate).ToArray();

        steps.Should().NotBeEmpty();
        double product = 1.0;
        foreach (var s in steps)
        {
            s.Should().BeInRange(0.5, 2.0);
            product *= s;
        }
        product.Should().BeApproximately(rate, 1e-9);
    }

    /// <summary>1x 不做变速，分解为单个 1.0 步。</summary>
    [Fact]
    public void FactorTempo_Unity_ReturnsSingleUnityStep()
    {
        var steps = FFmpegAudioTimeStretch.FactorTempo(1.0).ToArray();
        steps.Should().ContainSingle().Which.Should().Be(1.0);
    }
}