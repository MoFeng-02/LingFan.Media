using AwesomeAssertions;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Backends.FFmpeg.Integration.Tests;

/// <summary>FFmpeg 视频解码器的原生集成测试：真实码流解码后的帧数、尺寸、像素格式、时间戳与像素内容。</summary>
[Collection(NativeMediaCollection.Name)]
public sealed class VideoDecodeNativeTests
{
    private readonly NativeMediaFixture _fixture;

    /// <summary>初始化测试实例。</summary>
    /// <param name="fixture">共享夹具。</param>
    public VideoDecodeNativeTests(NativeMediaFixture fixture) => _fixture = fixture;

    /// <summary>视频解码用例参数。</summary>
    /// <param name="File">入库样本文件名。</param>
    /// <param name="Frames">期望的解码帧数。</param>
    /// <param name="Width">期望的帧宽。</param>
    /// <param name="Height">期望的帧高。</param>
    /// <param name="Format">期望的输出像素格式。</param>
    /// <param name="FirstPtsSeconds">首帧 PTS（秒）。</param>
    /// <param name="LastPtsSeconds">末帧 PTS（秒）。</param>
    public sealed record Case(
        string File, int Frames, int Width, int Height, PixelFormat Format, double FirstPtsSeconds, double LastPtsSeconds);

    /// <summary>覆盖 H.264/HEVC Main10/VP9/AV1/MPEG-4 与 MP4/MKV/TS/WebM/AVI 的视频解码矩阵。</summary>
    public static TheoryData<Case> Cases => new()
    {
        new Case("avsync_counter_12s_h264_aac.mp4", 360, 640, 360, PixelFormat.YUV420P, 0.0, 11.9667),
        new Case("avsync_counter_12s_h264_aac.mkv", 360, 640, 360, PixelFormat.YUV420P, 0.0, 11.9667),
        new Case("avsync_counter_12s_h264_aac.ts", 360, 640, 360, PixelFormat.YUV420P, 1.4667, 13.4333),
        new Case("avsync_counter_12s_hevc_main10_aac.mp4", 360, 640, 360, PixelFormat.BGRA32, 0.0, 11.9667),
        new Case("avsync_counter_12s_vp9_opus.webm", 360, 640, 360, PixelFormat.YUV420P, 0.0, 11.9667),
        new Case("avsync_counter_12s_av1_opus.webm", 360, 640, 360, PixelFormat.YUV420P, 0.0, 11.9667),
        new Case("avsync_counter_12s_mpeg4_pcm.avi", 360, 640, 360, PixelFormat.YUV420P, 0.0, 11.9667),
        new Case("avsync_counter_12s_mpeg4_mp3.avi", 360, 640, 360, PixelFormat.YUV420P, 0.0, 12.0),
    };

    /// <summary>整条视频轨逐帧解码：帧数、尺寸、像素格式、数据长度、PTS 递增与首末时间戳全部符合样本声明。</summary>
    /// <param name="c">用例参数。</param>
    /// <returns>测试任务。</returns>
    [Theory]
    [MemberData(nameof(Cases))]
    public async Task DecodeVideo_ProducesEveryFrameWithExpectedShapeAndTimestamps(Case c)
    {
        NativeTestEnvironment.RequireLibraryDirectory();
        int expectedDataLength = c.Format == PixelFormat.BGRA32
            ? c.Width * c.Height * 4
            : c.Width * c.Height * 3 / 2;

        int frames = 0;
        long previousTicks = -1;
        bool strictlyIncreasing = true;
        string? nonMonotonic = null;
        TimeSpan first = default;
        TimeSpan last = default;
        bool firstFrameYellow = false;
        bool midSecondFrameYellow = true;

        await NativeDecode.DecodeVideoAsync(_fixture, c.File, frame =>
        {
            frame.Width.Should().Be(c.Width);
            frame.Height.Should().Be(c.Height);
            frame.Format.Should().Be(c.Format);
            frame.Resource.Should().BeOfType<SoftwareFrameResource>();
            ((SoftwareFrameResource)frame.Resource!).Data.Length.Should().Be(expectedDataLength);

            long ticks = frame.Timestamp.Ticks;
            if (frames == 0)
            {
                first = frame.Timestamp;
                firstFrameYellow = VideoTopBar.IsYellow(frame);
            }
            else if (ticks <= previousTicks)
            {
                strictlyIncreasing = false;
                nonMonotonic ??= $"第 {frames} 帧 PTS {frame.Timestamp} 不大于上一帧 {TimeSpan.FromTicks(previousTicks)}";
            }
            // 每秒中段（相对首帧 +0.5s）的帧顶部横条应为非黄色背景，与整秒黄色横条形成内容对照。
            // 用相对时间而不是绝对 PTS：MPEG-TS 的原始 PTS 从 1.4667s 起，偏移不属于画面内容。
            double relative = (frame.Timestamp - first).TotalSeconds;
            if (Math.Abs(relative - (Math.Floor(relative) + 0.5)) < 0.01)
                midSecondFrameYellow = VideoTopBar.IsYellow(frame);

            previousTicks = ticks;
            last = frame.Timestamp;
            frames++;
        }, TestContext.Current.CancellationToken);

        frames.Should().Be(c.Frames);
        strictlyIncreasing.Should().BeTrue(nonMonotonic ?? "视频帧 PTS 应严格递增");
        first.TotalSeconds.Should().BeApproximately(c.FirstPtsSeconds, 0.02);
        last.TotalSeconds.Should().BeApproximately(c.LastPtsSeconds, 0.03);
        firstFrameYellow.Should().BeTrue("整秒起点的帧顶部横条为黄色");
        midSecondFrameYellow.Should().BeFalse("半秒处的帧顶部横条应恢复背景色");
    }
}
