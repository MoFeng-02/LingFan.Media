using AwesomeAssertions;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Backends.FFmpeg.Integration.Tests;

/// <summary>FFmpeg 解封装器的原生集成测试：真实容器解析、轨道元数据、逐包读取与定位。</summary>
[Collection(NativeMediaCollection.Name)]
public sealed class DemuxerNativeTests
{
    private readonly NativeMediaFixture _fixture;

    /// <summary>初始化测试实例。</summary>
    /// <param name="fixture">共享夹具。</param>
    public DemuxerNativeTests(NativeMediaFixture fixture) => _fixture = fixture;

    /// <summary>解封装用例参数。</summary>
    /// <param name="File">入库样本文件名。</param>
    /// <param name="Container">期望的容器格式。</param>
    /// <param name="Video">期望的视频编码。</param>
    /// <param name="Audio">期望的音频编码。</param>
    /// <param name="Width">期望的视频宽度。</param>
    /// <param name="Height">期望的视频高度。</param>
    /// <param name="VideoPackets">期望的视频包数（等于帧数）。</param>
    /// <param name="AudioSampleRate">期望的音频采样率。</param>
    /// <param name="DurationSeconds">期望的容器时长（秒）。</param>
    /// <param name="VideoStartSeconds">首个视频包的原始 PTS（秒）。</param>
    public sealed record Case(
        string File, ContainerFormat Container, VideoCodec Video, AudioCodec Audio,
        int Width, int Height, int VideoPackets, int AudioSampleRate, double DurationSeconds, double VideoStartSeconds);

    /// <summary>覆盖 MP4/MKV/TS/WebM/AVI 与 H.264/HEVC/VP9/AV1/MPEG-4 及 AAC/Opus/PCM/MP3 的样本矩阵。</summary>
    public static TheoryData<Case> Cases => new()
    {
        new Case("avsync_counter_12s_h264_aac.mp4", ContainerFormat.MP4, VideoCodec.H264, AudioCodec.AAC, 640, 360, 360, 48000, 12.000, 0.0),
        new Case("avsync_counter_12s_h264_aac.mkv", ContainerFormat.MKV, VideoCodec.H264, AudioCodec.AAC, 640, 360, 360, 48000, 12.021, 0.0),
        new Case("avsync_counter_12s_h264_aac.ts", ContainerFormat.TS, VideoCodec.H264, AudioCodec.AAC, 640, 360, 360, 48000, 12.021, 1.466667),
        new Case("avsync_counter_12s_hevc_main10_aac.mp4", ContainerFormat.MP4, VideoCodec.H265, AudioCodec.AAC, 640, 360, 360, 48000, 12.000, 0.0),
        new Case("avsync_counter_12s_vp9_opus.webm", ContainerFormat.MKV, VideoCodec.VP9, AudioCodec.Opus, 640, 360, 360, 48000, 12.008, 0.0),
        new Case("avsync_counter_12s_av1_opus.webm", ContainerFormat.MKV, VideoCodec.AV1, AudioCodec.Opus, 640, 360, 360, 48000, 12.008, 0.0),
        new Case("avsync_counter_12s_mpeg4_pcm.avi", ContainerFormat.AVI, VideoCodec.MPEG4, AudioCodec.PCM, 640, 360, 360, 48000, 12.000, 0.0),
        new Case("avsync_counter_12s_mpeg4_mp3.avi", ContainerFormat.AVI, VideoCodec.MPEG4, AudioCodec.MP3, 640, 360, 360, 44100, 12.042, 0.0),
    };

    /// <summary>打开样本后轨道元数据、容器时长与逐包读取结果均与容器声明一致。</summary>
    /// <param name="c">用例参数。</param>
    /// <returns>测试任务。</returns>
    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Open_ReadsTracksMetadataAndEveryPacket(Case c)
    {
        NativeTestEnvironment.RequireLibraryDirectory();
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using DemuxSession session = await DemuxSession.OpenAsync(_fixture, c.File, ct);
        IMediaDemuxer demuxer = session.Demuxer;

        demuxer.Metadata.ContainerFormat.Should().Be(c.Container);
        demuxer.Metadata.Duration.TotalSeconds.Should().BeApproximately(c.DurationSeconds, 0.25);

        demuxer.Tracks.Should().HaveCount(2);
        MediaTrack video = demuxer.Tracks.Single(t => t.Type == TrackType.Video);
        video.VideoCodec.Should().Be(c.Video);
        video.VideoInfo.Should().NotBeNull();
        video.VideoInfo!.Width.Should().Be(c.Width);
        video.VideoInfo.Height.Should().Be(c.Height);
        video.VideoInfo.FrameRate.Should().BeApproximately(30f, 0.1f);

        MediaTrack audio = demuxer.Tracks.Single(t => t.Type == TrackType.Audio);
        audio.AudioCodec.Should().Be(c.Audio);
        audio.AudioInfo.Should().NotBeNull();
        audio.AudioInfo!.SampleRate.Should().Be(c.AudioSampleRate);
        audio.AudioInfo.Channels.Should().Be(2);

        int videoPackets = 0;
        int audioPackets = 0;
        int videoKeyFrames = 0;
        TimeSpan firstVideoPts = TimeSpan.MinValue;
        TimeSpan lastAudioPts = TimeSpan.MinValue;
        bool audioMonotonic = true;

        await session.ReadAllPacketsAsync(packet =>
        {
            packet.Data.Length.Should().BeGreaterThan(0);
            if (packet.TrackIndex == video.Index)
            {
                if (videoPackets == 0)
                    firstVideoPts = packet.Timestamp;
                if (packet.KeyFrame)
                    videoKeyFrames++;
                videoPackets++;
            }
            else if (packet.TrackIndex == audio.Index)
            {
                if (audioPackets > 0 && packet.Timestamp < lastAudioPts)
                    audioMonotonic = false;
                lastAudioPts = packet.Timestamp;
                audioPackets++;
            }
        }, ct);

        videoPackets.Should().Be(c.VideoPackets);
        videoKeyFrames.Should().BeGreaterThan(0);
        audioPackets.Should().BeGreaterThan(0);
        audioMonotonic.Should().BeTrue();
        firstVideoPts.TotalSeconds.Should().BeApproximately(c.VideoStartSeconds, 0.02);
    }

    /// <summary>
    /// 定位到中段时落在目标之前（或恰在目标）的关键帧，继续读取能跨过目标时间；再定位回零能回到起点关键帧。
    /// </summary>
    /// <returns>测试任务。</returns>
    [Fact]
    public async Task Seek_LandsOnKeyframeAtOrBeforeTarget_AndRewinds()
    {
        NativeTestEnvironment.RequireLibraryDirectory();
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using DemuxSession session = await DemuxSession.OpenAsync(_fixture, "avsync_counter_12s_mpeg4_pcm.avi", ct);
        IMediaDemuxer demuxer = session.Demuxer;
        MediaTrack video = demuxer.Tracks.Single(t => t.Type == TrackType.Video);

        // 先消耗一些包，确认定位不依赖「尚未读取」的初始状态。
        for (int i = 0; i < 10; i++)
        {
            MediaPacket? consumed = await demuxer.ReadPacketAsync(ct);
            consumed.Should().NotBeNull();
            consumed!.Dispose();
        }

        (await demuxer.SeekAsync(TimeSpan.FromSeconds(6), ct)).Should().BeTrue();
        MediaPacket? first = await ReadNextVideoPacketAsync(demuxer, video.Index, ct);
        first.Should().NotBeNull();
        first!.KeyFrame.Should().BeTrue();
        first.Timestamp.Should().BeLessThanOrEqualTo(TimeSpan.FromSeconds(6));
        first.Timestamp.Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(5.2));
        first.Dispose();

        // 继续读取应跨过目标时间，证明定位后数据连续。
        TimeSpan lastSeen = TimeSpan.MinValue;
        bool reachedTarget = false;
        while (await demuxer.ReadPacketAsync(ct) is { } packet)
        {
            try
            {
                if (packet.TrackIndex != video.Index)
                    continue;
                lastSeen = packet.Timestamp;
                if (packet.Timestamp >= TimeSpan.FromSeconds(6))
                {
                    reachedTarget = true;
                    break;
                }
            }
            finally
            {
                packet.Dispose();
            }
        }
        reachedTarget.Should().BeTrue();
        lastSeen.Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(6));

        (await demuxer.SeekAsync(TimeSpan.Zero, ct)).Should().BeTrue();
        MediaPacket? rewound = await ReadNextVideoPacketAsync(demuxer, video.Index, ct);
        rewound.Should().NotBeNull();
        rewound!.KeyFrame.Should().BeTrue();
        rewound.Timestamp.Should().BeLessThanOrEqualTo(TimeSpan.FromMilliseconds(100));
        rewound.Dispose();
    }

    private static async Task<MediaPacket?> ReadNextVideoPacketAsync(IMediaDemuxer demuxer, int videoTrackIndex, CancellationToken ct)
    {
        while (await demuxer.ReadPacketAsync(ct) is { } packet)
        {
            if (packet.TrackIndex == videoTrackIndex)
                return packet;
            packet.Dispose();
        }
        return null;
    }
}
