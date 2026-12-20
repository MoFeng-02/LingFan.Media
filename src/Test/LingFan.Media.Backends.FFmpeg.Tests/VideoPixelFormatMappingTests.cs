using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.FFmpeg.Decoders;
using LingFan.Media.Backends.FFmpeg.Interop;

namespace LingFan.Media.Backends.FFmpeg.Tests;

/// <summary>
/// FFmpeg 像素格式到中立像素格式的映射测试：锚定已支持格式的正确对应关系，
/// 含 10-bit 的 P010/YUV420P10 大小端与交错/平面格式。源格式以整型传入（枚举为内部类型）。
/// </summary>
public sealed class VideoPixelFormatMappingTests
{
    [Theory]
    [InlineData((int)AVPixelFormat.AV_PIX_FMT_YUV420P, PixelFormat.YUV420P)]
    [InlineData((int)AVPixelFormat.AV_PIX_FMT_YUV422P, PixelFormat.YUV422P)]
    [InlineData((int)AVPixelFormat.AV_PIX_FMT_YUV444P, PixelFormat.YUV444P)]
    [InlineData((int)AVPixelFormat.AV_PIX_FMT_NV12, PixelFormat.NV12)]
    [InlineData((int)AVPixelFormat.AV_PIX_FMT_NV21, PixelFormat.NV21)]
    [InlineData((int)AVPixelFormat.AV_PIX_FMT_P010LE, PixelFormat.P010)]
    [InlineData((int)AVPixelFormat.AV_PIX_FMT_P010BE, PixelFormat.P010)]
    [InlineData((int)AVPixelFormat.AV_PIX_FMT_YUV420P10LE, PixelFormat.YUV420P10)]
    [InlineData((int)AVPixelFormat.AV_PIX_FMT_YUV420P10BE, PixelFormat.YUV420P10)]
    [InlineData((int)AVPixelFormat.AV_PIX_FMT_BGRA, PixelFormat.BGRA32)]
    [InlineData((int)AVPixelFormat.AV_PIX_FMT_RGBA, PixelFormat.RGBA32)]
    [InlineData((int)AVPixelFormat.AV_PIX_FMT_RGB24, PixelFormat.RGB24)]
    public void MapPixelFormat_KnownFormat_MapsToNeutralFormat(int source, PixelFormat expected)
    {
        FFmpegVideoDecoder.MapPixelFormatFromFFmpeg((AVPixelFormat)source).Should().Be(expected);
    }
}