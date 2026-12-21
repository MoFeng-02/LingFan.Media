using LingFan.Media.Abstractions;
using LingFan.Media.Backends.OpenHarmony;

namespace LingFan.Media.Backends.OpenHarmony.Tests;

// MIME 映射判据：期望值来自 OpenHarmony NDK 头文件的 MIME 常量与契约枚举定义（外部权威），
// 不是把实现抄一遍。红的时候说明映射表被改坏（错配/漏配/未知值静默通过）。
public class CodecMapsTests
{
    [Theory]
    [InlineData("video/avc", VideoCodec.H264)]
    [InlineData("video/hevc", VideoCodec.H265)]
    [InlineData("video/av01", VideoCodec.AV1)]
    [InlineData("video/x-vnd.on2.vp9", VideoCodec.VP9)]
    [InlineData("video/mp4v-es", VideoCodec.MPEG4)]
    public void MimeToVideoCodec_KnownMime_MapsToContractEnum(string mime, VideoCodec expected)
    {
        OpenHarmonyCodecMaps.MimeToVideoCodec(mime).Should().Be(expected);
    }

    [Theory]
    [InlineData("audio/mp4a-latm", AudioCodec.AAC)]
    [InlineData("audio/mpeg", AudioCodec.MP3)]
    [InlineData("audio/flac", AudioCodec.FLAC)]
    [InlineData("audio/opus", AudioCodec.Opus)]
    [InlineData("audio/vorbis", AudioCodec.Vorbis)]
    [InlineData("audio/ac3", AudioCodec.AC3)]
    [InlineData("audio/raw", AudioCodec.PCM)]
    public void MimeToAudioCodec_KnownMime_MapsToContractEnum(string mime, AudioCodec expected)
    {
        OpenHarmonyCodecMaps.MimeToAudioCodec(mime).Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("video/unknown-codec")]
    [InlineData("audio/mp4a-latm")] // 音频 MIME 不得被认成视频
    public void MimeToVideoCodec_UnknownOrWrongDomain_ReturnsUnknown(string? mime)
    {
        OpenHarmonyCodecMaps.MimeToVideoCodec(mime).Should().Be(VideoCodec.Unknown);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("audio/unknown-codec")]
    [InlineData("video/avc")] // 视频 MIME 不得被认成音频
    public void MimeToAudioCodec_UnknownOrWrongDomain_ReturnsUnknown(string? mime)
    {
        OpenHarmonyCodecMaps.MimeToAudioCodec(mime).Should().Be(AudioCodec.Unknown);
    }

    [Theory]
    [InlineData(VideoCodec.H264, "video/avc")]
    [InlineData(VideoCodec.H265, "video/hevc")]
    public void VideoCodecToMime_Supported_RoundTrips(VideoCodec codec, string expected)
    {
        string? mime = OpenHarmonyCodecMaps.VideoCodecToMime(codec);
        mime.Should().Be(expected);
        OpenHarmonyCodecMaps.MimeToVideoCodec(mime).Should().Be(codec);
    }

    [Theory]
    [InlineData(AudioCodec.AAC, "audio/mp4a-latm")]
    [InlineData(AudioCodec.MP3, "audio/mpeg")]
    public void AudioCodecToMime_Supported_RoundTrips(AudioCodec codec, string expected)
    {
        string? mime = OpenHarmonyCodecMaps.AudioCodecToMime(codec);
        mime.Should().Be(expected);
        OpenHarmonyCodecMaps.MimeToAudioCodec(mime).Should().Be(codec);
    }

    [Fact]
    public void VideoCodecToMime_Unsupported_ReturnsNull()
    {
        // MPEG2 与 Unknown 不在支持面：必须显式 null（调用方拒绝），不得返回任意 MIME。
        OpenHarmonyCodecMaps.VideoCodecToMime(VideoCodec.MPEG2).Should().BeNull();
        OpenHarmonyCodecMaps.VideoCodecToMime(VideoCodec.Unknown).Should().BeNull();
    }

    [Fact]
    public void AudioCodecToMime_Unsupported_ReturnsNull()
    {
        OpenHarmonyCodecMaps.AudioCodecToMime(AudioCodec.Unknown).Should().BeNull();
    }

    [Theory]
    [InlineData("video/avc", TrackType.Video)]
    [InlineData("audio/mp4a-latm", TrackType.Audio)]
    [InlineData("text/plain", TrackType.Subtitle)]
    [InlineData("application/x-subrip", TrackType.Subtitle)]
    public void MimeToTrackType_KnownPrefix_Classifies(string mime, TrackType expected)
    {
        OpenHarmonyCodecMaps.MimeToTrackType(mime).Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("image/jpeg")]
    public void MimeToTrackType_Unknown_ReturnsNull(string? mime)
    {
        OpenHarmonyCodecMaps.MimeToTrackType(mime).Should().BeNull();
    }

    [Theory]
    [InlineData("video/mp4", ContainerFormat.MP4)]
    [InlineData("audio/mp4", ContainerFormat.MP4)]
    [InlineData("video/x-matroska", ContainerFormat.MKV)]
    [InlineData("video/webm", ContainerFormat.WebM)]
    [InlineData("video/mp2t", ContainerFormat.TS)]
    public void MimeToContainerFormat_Known_Maps(string mime, ContainerFormat expected)
    {
        OpenHarmonyCodecMaps.MimeToContainerFormat(mime).Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("video/unknown")]
    public void MimeToContainerFormat_Unknown_ReturnsUnknown(string? mime)
    {
        OpenHarmonyCodecMaps.MimeToContainerFormat(mime).Should().Be(ContainerFormat.Unknown);
    }
}