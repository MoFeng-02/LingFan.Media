using AwesomeAssertions;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Outputs.Wasapi.Tests;

/// <summary>
/// WASAPI 帧参数校验契约：声道数/采样率/采样格式/数据尺寸与输出配置一致才放行。
/// 不匹配是管线 bug，必须抛异常经 Submit 冒泡，不得静默按错误参数播出。
/// </summary>
public sealed class FrameFormatValidationTests
{
    private static AudioFrame Frame(int sampleRate, int channels, SampleFormat format, int frameCount, int dataBytes) =>
        new(new byte[dataBytes], sampleRate, channels, format, TimeSpan.Zero, TimeSpan.FromMilliseconds(10), frameCount);

    /// <summary>声道数与输出配置不匹配抛 ArgumentException。</summary>
    [Fact]
    public void ValidateFrameFormat_ChannelsMismatch_Throws()
    {
        var frame = Frame(48000, 1, SampleFormat.S16, 100, 200);

        var act = () => WasapiRenderLoop.ValidateFrameFormat(frame, outputChannels: 2, outputSampleRate: 48000);

        act.Should().Throw<ArgumentException>();
    }

    /// <summary>采样率与输出配置不匹配抛 ArgumentException（与声道数校验对称）。</summary>
    [Fact]
    public void ValidateFrameFormat_SampleRateMismatch_Throws()
    {
        var frame = Frame(44100, 2, SampleFormat.S16, 100, 400);

        var act = () => WasapiRenderLoop.ValidateFrameFormat(frame, outputChannels: 2, outputSampleRate: 48000);

        act.Should().Throw<ArgumentException>();
    }

    /// <summary>数据尺寸不足抛 ArgumentException。</summary>
    [Fact]
    public void ValidateFrameFormat_UndersizedData_Throws()
    {
        // 100 样本 x 2 声道 x S16(2 字节) = 400 字节；399 不足
        var frame = Frame(48000, 2, SampleFormat.S16, 100, 399);

        var act = () => WasapiRenderLoop.ValidateFrameFormat(frame, outputChannels: 2, outputSampleRate: 48000);

        act.Should().Throw<ArgumentException>();
    }

    /// <summary>不支持的采样格式抛 NotSupportedException。</summary>
    [Fact]
    public void ValidateFrameFormat_UnsupportedFormat_Throws()
    {
        var frame = Frame(48000, 2, (SampleFormat)99, 100, 400);

        var act = () => WasapiRenderLoop.ValidateFrameFormat(frame, outputChannels: 2, outputSampleRate: 48000);

        act.Should().Throw<NotSupportedException>();
    }

    /// <summary>每样本字节数按采样格式解析：S16=2，S32/F32=4。</summary>
    /// <param name="format">采样格式。</param>
    /// <param name="expectedBytesPerSample">期望的每样本字节数。</param>
    [Theory]
    [InlineData(SampleFormat.S16, 2)]
    [InlineData(SampleFormat.S32, 4)]
    [InlineData(SampleFormat.F32, 4)]
    public void ValidateFrameFormat_ValidFormat_ReturnsBytesPerSample(SampleFormat format, int expectedBytesPerSample)
    {
        int bytesPerSample = expectedBytesPerSample;
        var frame = Frame(48000, 2, format, 100, 100 * 2 * bytesPerSample);

        int result = WasapiRenderLoop.ValidateFrameFormat(frame, outputChannels: 2, outputSampleRate: 48000);

        result.Should().Be(expectedBytesPerSample);
    }

    /// <summary>数据尺寸恰好足够或更大均放行（只设下限，不设上限）。</summary>
    [Fact]
    public void ValidateFrameFormat_ExactOrLargerData_Accepted()
    {
        var exact = Frame(48000, 2, SampleFormat.S16, 100, 400);
        var larger = Frame(48000, 2, SampleFormat.S16, 100, 512);

        WasapiRenderLoop.ValidateFrameFormat(exact, 2, 48000).Should().Be(2);
        WasapiRenderLoop.ValidateFrameFormat(larger, 2, 48000).Should().Be(2);
    }
}
