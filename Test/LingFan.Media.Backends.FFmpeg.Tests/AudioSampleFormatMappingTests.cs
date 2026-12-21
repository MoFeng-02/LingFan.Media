using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.FFmpeg.Decoders;
using LingFan.Media.Backends.FFmpeg.Interop;

namespace LingFan.Media.Backends.FFmpeg.Tests;

/// <summary>
/// FFmpeg 采样格式到中立采样格式的映射测试：锚定已支持格式的对应关系，
/// 并验证中立枚举无法表示的格式必须 fail-closed，不得默认标为 S16。
/// </summary>
public sealed class AudioSampleFormatMappingTests
{
    [Theory]
    [InlineData((int)AVSampleFormat.AV_SAMPLE_FMT_S16, SampleFormat.S16)]
    [InlineData((int)AVSampleFormat.AV_SAMPLE_FMT_S16P, SampleFormat.S16)]
    [InlineData((int)AVSampleFormat.AV_SAMPLE_FMT_S32, SampleFormat.S32)]
    [InlineData((int)AVSampleFormat.AV_SAMPLE_FMT_S32P, SampleFormat.S32)]
    [InlineData((int)AVSampleFormat.AV_SAMPLE_FMT_FLT, SampleFormat.F32)]
    [InlineData((int)AVSampleFormat.AV_SAMPLE_FMT_FLTP, SampleFormat.F32)]
    public void MapSampleFormat_KnownFormat_MapsToNeutralFormat(int source, SampleFormat expected)
    {
        FFmpegAudioDecoder.MapSampleFormatFromFFmpeg((AVSampleFormat)source).Should().Be(expected);
    }

    /// <summary>中立枚举无法表示的格式必须 fail-closed，不得默认标为 S16 产出错位 PCM。</summary>
    [Theory]
    [InlineData((int)AVSampleFormat.AV_SAMPLE_FMT_U8)]
    [InlineData((int)AVSampleFormat.AV_SAMPLE_FMT_U8P)]
    [InlineData((int)AVSampleFormat.AV_SAMPLE_FMT_DBL)]
    [InlineData((int)AVSampleFormat.AV_SAMPLE_FMT_DBLP)]
    [InlineData((int)AVSampleFormat.AV_SAMPLE_FMT_S64)]
    [InlineData((int)AVSampleFormat.AV_SAMPLE_FMT_S64P)]
    [InlineData((int)AVSampleFormat.AV_SAMPLE_FMT_NONE)]
    public void MapSampleFormat_UnrepresentableFormat_FailsClosed(int source)
    {
        var act = () => FFmpegAudioDecoder.MapSampleFormatFromFFmpeg((AVSampleFormat)source);

        act.Should().Throw<NotSupportedException>();
    }

    /// <summary>输出目标采样格式只接受中立枚举已定义的三种格式，未知枚举值同样 fail-closed。</summary>
    [Fact]
    public void MapTargetSampleFormat_UnknownEnumValue_FailsClosed()
    {
        var act = () => FFmpegAudioDecoder.MapTargetSampleFormat((SampleFormat)99);

        act.Should().Throw<NotSupportedException>();
    }
}
