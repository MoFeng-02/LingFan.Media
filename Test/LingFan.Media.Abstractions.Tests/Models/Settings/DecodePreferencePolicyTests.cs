using AwesomeAssertions;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Abstractions.Tests;

/// <summary>
/// <see cref="DecodePreferencePolicy"/> 的解码成本分与阈值判定：权重组合、信息不足的归零、
/// 以及「恰好等于阈值」算超限这一边界口径。
/// </summary>
/// <remarks>
/// 期望值全部为手算常量（宽 x 高 x 帧率 x 权重），不在测试里重算一遍被测公式：
/// 复述实现会让公式算错时用例跟着一起错，永远绿。
/// </remarks>
public sealed class DecodePreferencePolicyTests
{
    private static VideoTrackInfo Track(int width, int height, float frameRate,
        PixelFormat format = PixelFormat.YUV420P) => new()
        {
            Width = width,
            Height = height,
            FrameRate = frameRate,
            PixelFormat = format,
        };

    /// <summary>轨道信息为 null 时返回 0，表示「信息不足、无法判定」而非「成本为零」。</summary>
    [Fact]
    public void ComputeScore_NullInfo_ReturnsZero()
    {
        DecodePreferencePolicy.ComputeScore(null, VideoCodec.H264).Should().Be(0);
    }

    /// <summary>宽或高非正时返回 0（损坏的轨道信息不应参与判定）。</summary>
    [Theory]
    [InlineData(0, 1080)]
    [InlineData(1920, 0)]
    [InlineData(-1, 1080)]
    public void ComputeScore_NonPositiveDimension_ReturnsZero(int width, int height)
    {
        DecodePreferencePolicy.ComputeScore(Track(width, height, 30), VideoCodec.H264).Should().Be(0);
    }

    /// <summary>1080p@60 H.264 8-bit 的手算成本分为 124416000。</summary>
    [Fact]
    public void ComputeScore_1080p60H264_MatchesHandComputedValue()
    {
        DecodePreferencePolicy.ComputeScore(Track(1920, 1080, 60), VideoCodec.H264)
            .Should().Be(124_416_000);
    }

    /// <summary>同一分辨率下 H.265 权重 1.6 使成本分变为 1.6 倍。</summary>
    [Fact]
    public void ComputeScore_SameResolutionH265_IsSixtyPercentHigherThanH264()
    {
        long h264 = DecodePreferencePolicy.ComputeScore(Track(1920, 1080, 60), VideoCodec.H264);
        long h265 = DecodePreferencePolicy.ComputeScore(Track(1920, 1080, 60), VideoCodec.H265);

        h265.Should().Be(199_065_600);
        h265.Should().Be(h264 + h264 / 10 * 6);
    }

    /// <summary>AV1 权重 2.2 是最高档，同参数下成本分高于 H.265。</summary>
    [Fact]
    public void ComputeScore_Av1_HasHighestWeight()
    {
        long av1 = DecodePreferencePolicy.ComputeScore(Track(1920, 1080, 60), VideoCodec.AV1);
        long h265 = DecodePreferencePolicy.ComputeScore(Track(1920, 1080, 60), VideoCodec.H265);

        av1.Should().Be(273_715_200);
        av1.Should().BeGreaterThan(h265);
    }

    /// <summary>未知编码按基准权重 1.0 计，与 H.264 同分。</summary>
    [Fact]
    public void ComputeScore_UnknownCodec_FallsBackToBaseWeight()
    {
        long unknown = DecodePreferencePolicy.ComputeScore(Track(1920, 1080, 60), VideoCodec.Unknown);
        long h264 = DecodePreferencePolicy.ComputeScore(Track(1920, 1080, 60), VideoCodec.H264);

        unknown.Should().Be(h264);
    }

    /// <summary>codec 为 null 时同样按基准权重计，不抛。</summary>
    [Fact]
    public void ComputeScore_NullCodec_DoesNotThrowAndUsesBaseWeight()
    {
        DecodePreferencePolicy.ComputeScore(Track(1920, 1080, 60), null).Should().Be(124_416_000);
    }

    /// <summary>10-bit 格式权重 1.3：同参数下成本分为 8-bit 的 1.3 倍。</summary>
    [Fact]
    public void ComputeScore_TenBitFormat_AppliesThirtyPercentWeight()
    {
        long eightBit = DecodePreferencePolicy.ComputeScore(
            Track(1920, 1080, 60, PixelFormat.YUV420P), VideoCodec.H264);
        long tenBit = DecodePreferencePolicy.ComputeScore(
            Track(1920, 1080, 60, PixelFormat.P010), VideoCodec.H264);

        tenBit.Should().Be(161_740_800);
        tenBit.Should().BeGreaterThan(eightBit);
    }

    /// <summary>帧率为 0 或负时按 1 fps 计（下限钳位），避免成本分归零使超限判定永远不触发。</summary>
    [Theory]
    [InlineData(0f)]
    [InlineData(-30f)]
    public void ComputeScore_NonPositiveFrameRate_ClampsToOneFps(float frameRate)
    {
        DecodePreferencePolicy.ComputeScore(Track(1920, 1080, frameRate), VideoCodec.H264)
            .Should().Be(2_073_600);
    }

    /// <summary>成本分恰好等于阈值即算超限（判据是 &gt;= 不是 &gt;）。</summary>
    [Fact]
    public void ExceedsSoftwareDecodeCapability_ScoreExactlyAtThreshold_ReturnsTrue()
    {
        VideoTrackInfo info = Track(1920, 1080, 60);

        DecodePreferencePolicy.ExceedsSoftwareDecodeCapability(info, VideoCodec.H264, 124_416_000)
            .Should().BeTrue();
    }

    /// <summary>阈值比成本分高 1 即不超限——边界另一侧。</summary>
    [Fact]
    public void ExceedsSoftwareDecodeCapability_ScoreOneBelowThreshold_ReturnsFalse()
    {
        VideoTrackInfo info = Track(1920, 1080, 60);

        DecodePreferencePolicy.ExceedsSoftwareDecodeCapability(info, VideoCodec.H264, 124_416_001)
            .Should().BeFalse();
    }

    /// <summary>不传阈值时用默认值 300000000：1440p@60 H.265（353894400）超限。</summary>
    [Fact]
    public void ExceedsSoftwareDecodeCapability_DefaultThreshold_Flags1440pH265()
    {
        DecodePreferencePolicy.DefaultSoftwareDecodeThreshold.Should().Be(300_000_000);

        DecodePreferencePolicy.ExceedsSoftwareDecodeCapability(Track(2560, 1440, 60), VideoCodec.H265)
            .Should().BeTrue();
    }

    /// <summary>不传阈值时 1080p@60 H.264（124416000）不超限，仍走软解。</summary>
    [Fact]
    public void ExceedsSoftwareDecodeCapability_DefaultThreshold_DoesNotFlag1080pH264()
    {
        DecodePreferencePolicy.ExceedsSoftwareDecodeCapability(Track(1920, 1080, 60), VideoCodec.H264)
            .Should().BeFalse();
    }

    /// <summary>信息不足时成本分为 0，不超限（不虚报可硬解）。</summary>
    [Fact]
    public void ExceedsSoftwareDecodeCapability_NullInfo_ReturnsFalse()
    {
        DecodePreferencePolicy.ExceedsSoftwareDecodeCapability(null, VideoCodec.AV1).Should().BeFalse();
    }

    /// <summary>只有 P010 与 YUV420P10 记 10 位深，其余格式一律 8。</summary>
    [Theory]
    [InlineData(PixelFormat.P010, 10)]
    [InlineData(PixelFormat.YUV420P10, 10)]
    [InlineData(PixelFormat.YUV420P, 8)]
    [InlineData(PixelFormat.NV12, 8)]
    [InlineData(PixelFormat.BGRA32, 8)]
    [InlineData(PixelFormat.RGB24, 8)]
    public void BitDepthOf_MapsFormatToDepth(PixelFormat format, int expected)
    {
        DecodePreferencePolicy.BitDepthOf(format).Should().Be(expected);
    }
}
