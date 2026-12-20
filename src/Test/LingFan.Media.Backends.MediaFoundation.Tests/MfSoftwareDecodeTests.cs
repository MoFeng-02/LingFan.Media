using AwesomeAssertions;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Backends.MediaFoundation.Tests;

/// <summary>
/// MediaFoundation 后端软件路径的原生集成测试：真实系统 MF 解码入库自产 CC0 样本，
/// 验证解封装轨道信息、视频逐帧解码（帧数/尺寸/像素格式/时间戳/画面内容）与音频解码（格式/总样本）。
/// </summary>
[Collection(MfCollection.Name)]
public sealed class MfSoftwareDecodeTests
{
    private const string SampleFile = "avsync_counter_12s_h264_aac.mp4";

    private readonly MfFixture _fixture;

    /// <summary>初始化测试实例。</summary>
    /// <param name="fixture">共享夹具。</param>
    public MfSoftwareDecodeTests(MfFixture fixture) => _fixture = fixture;

    /// <summary>打开样本后轨道编码/尺寸/采样率与容器时长符合样本声明。</summary>
    /// <returns>测试任务。</returns>
    [Fact]
    public async Task Open_ReadsTracksAndMetadata()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using MfDemuxSession session = await MfDemuxSession.OpenAsync(_fixture, SampleFile, ct);
        IMediaDemuxer demuxer = session.Demuxer;

        demuxer.Metadata.Duration.TotalSeconds.Should().BeApproximately(12.0, 0.25);
        demuxer.Tracks.Should().HaveCount(2);

        MediaTrack video = demuxer.Tracks.Single(t => t.Type == TrackType.Video);
        video.VideoCodec.Should().Be(VideoCodec.H264);
        video.VideoInfo.Should().NotBeNull();
        video.VideoInfo!.Width.Should().Be(640);
        video.VideoInfo.Height.Should().Be(360);
        video.VideoInfo.FrameRate.Should().BeApproximately(30f, 0.1f);

        MediaTrack audio = demuxer.Tracks.Single(t => t.Type == TrackType.Audio);
        audio.AudioCodec.Should().Be(AudioCodec.AAC);
        audio.AudioInfo.Should().NotBeNull();
        audio.AudioInfo!.SampleRate.Should().Be(48000);
        audio.AudioInfo.Channels.Should().Be(2);
    }

    /// <summary>
    /// 非「整帧重排延迟」的时间线不做校正：MKV 两流起点一致（差 0）；TS 两流起点相差音频 priming
    /// （约 21.3ms，不是视频帧时长的整数倍）——两者都保留 MF 给出的原始相对起点。
    /// </summary>
    /// <param name="fileName">入库样本文件名。</param>
    /// <param name="expectedVideoMinusAudioSeconds">期望的首视频包减首音频包时间戳差（秒）。</param>
    /// <returns>测试任务。</returns>
    [Theory]
    [InlineData("avsync_counter_12s_h264_aac.mkv", 0.0)]
    [InlineData("avsync_counter_12s_h264_aac.ts", 0.0213)]
    public async Task VideoTimestamp_NotShifted_WhenOffsetIsNotWholeFrames(string fileName, double expectedVideoMinusAudioSeconds)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using MfDemuxSession session = await MfDemuxSession.OpenAsync(_fixture, fileName, ct);
        IMediaDemuxer demuxer = session.Demuxer;
        MediaTrack video = demuxer.Tracks.Single(t => t.Type == TrackType.Video);
        MediaTrack audio = demuxer.Tracks.Single(t => t.Type == TrackType.Audio);

        TimeSpan? firstVideo = null;
        TimeSpan? firstAudio = null;
        while ((firstVideo is null || firstAudio is null) && await demuxer.ReadPacketAsync(ct) is { } packet)
        {
            try
            {
                if (packet.TrackIndex == video.Index && firstVideo is null)
                    firstVideo = packet.Timestamp;
                else if (packet.TrackIndex == audio.Index && firstAudio is null)
                    firstAudio = packet.Timestamp;
            }
            finally
            {
                packet.Dispose();
            }
        }

        firstVideo.Should().NotBeNull();
        firstAudio.Should().NotBeNull();
        (firstVideo!.Value - firstAudio!.Value).TotalSeconds
            .Should().BeApproximately(expectedVideoMinusAudioSeconds, 0.01, "非整帧倍数的起点差不做时间戳校正");
    }

    /// <summary>
    /// 软件路径（关闭硬件加速）逐帧解码整条视频轨：解码器自报非硬解，帧数/尺寸/像素格式/数据长度/
    /// 时间戳递增与首末时间符合样本声明，且首帧顶部黄色横条、半秒处恢复背景色。
    /// </summary>
    /// <returns>测试任务。</returns>
    [Fact]
    public async Task DecodeVideo_SoftwarePath_ProducesEveryFrameWithExpectedShapeAndTimestamps()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using MfDemuxSession session = await MfDemuxSession.OpenAsync(_fixture, SampleFile, ct);
        IMediaDemuxer demuxer = session.Demuxer;
        MediaTrack track = demuxer.Tracks.Single(t => t.Type == TrackType.Video);
        VideoTrackInfo info = track.VideoInfo!;

        using IVideoDecoder decoder = _fixture.VideoDecoderFactory.Create(track.VideoCodec!.Value, new VideoSettings
        {
            CodecConfiguration = info.CodecConfiguration,
            TimeBase = info.TimeBase,
            Width = info.Width > 0 ? info.Width : null,
            Height = info.Height > 0 ? info.Height : null,
            EnableHardwareAcceleration = false,
        });
        decoder.IsHardwareAccelerated.Should().BeFalse("软件路径必须明确关闭硬件加速");

        int frames = 0;
        long previousTicks = -1;
        bool strictlyIncreasing = true;
        TimeSpan first = default;
        TimeSpan last = default;
        bool firstFrameYellow = false;
        bool midSecondFrameYellow = true;
        int expectedDataLength = 640 * 360 * 3 / 2;

        void Consume(VideoFrame frame)
        {
            frame.Width.Should().Be(640);
            frame.Height.Should().Be(360);
            frame.Format.Should().Be(PixelFormat.NV12);
            frame.Resource.Should().BeOfType<SoftwareFrameResource>();
            ((SoftwareFrameResource)frame.Resource!).Data.Length.Should().Be(expectedDataLength);

            long ticks = frame.Timestamp.Ticks;
            if (frames == 0)
            {
                first = frame.Timestamp;
                firstFrameYellow = Nv12TopBar.IsYellow(frame);
            }
            else if (ticks <= previousTicks)
            {
                strictlyIncreasing = false;
            }
            double relative = (frame.Timestamp - first).TotalSeconds;
            if (Math.Abs(relative - (Math.Floor(relative) + 0.5)) < 0.01)
                midSecondFrameYellow = Nv12TopBar.IsYellow(frame);

            previousTicks = ticks;
            last = frame.Timestamp;
            frames++;
        }

        while (await demuxer.ReadPacketAsync(ct) is { } packet)
        {
            try
            {
                if (packet.TrackIndex != track.Index)
                    continue;
                if (await decoder.DecodeAsync(packet) is { } frame)
                {
                    try
                    {
                        Consume(frame);
                    }
                    finally
                    {
                        frame.Dispose();
                    }
                }
            }
            finally
            {
                packet.Dispose();
            }
        }
        while (await decoder.FlushAsync() is { } frame)
        {
            try
            {
                Consume(frame);
            }
            finally
            {
                frame.Dispose();
            }
        }

        frames.Should().Be(360);
        strictlyIncreasing.Should().BeTrue("视频帧 PTS 应严格递增");
        // 与容器 PTS 时间线一致：MF 按首 DTS 归零带来的 B 帧重排延迟平移已由解封装层校正。
        first.TotalSeconds.Should().BeApproximately(0.0, 0.02);
        last.TotalSeconds.Should().BeApproximately(11.9667, 0.03);
        firstFrameYellow.Should().BeTrue("整秒起点的帧顶部横条为黄色");
        midSecondFrameYellow.Should().BeFalse("半秒处的帧顶部横条应恢复背景色");
    }

    /// <summary>
    /// 软件路径逐帧解码整条音频轨：采样率/声道/采样格式/总样本时长与非静音内容符合样本声明。
    /// </summary>
    /// <returns>测试任务。</returns>
    [Fact]
    public async Task DecodeAudio_ProducesFullDurationWithExpectedFormat()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using MfDemuxSession session = await MfDemuxSession.OpenAsync(_fixture, SampleFile, ct);
        IMediaDemuxer demuxer = session.Demuxer;
        MediaTrack track = demuxer.Tracks.Single(t => t.Type == TrackType.Audio);
        AudioTrackInfo info = track.AudioInfo!;

        using IAudioDecoder decoder = _fixture.AudioDecoderFactory.Create(track.AudioCodec!.Value, new AudioSettings
        {
            CodecConfiguration = info.CodecConfiguration,
            TimeBase = info.TimeBase,
            SourceSampleRate = info.SampleRate > 0 ? info.SampleRate : null,
            SourceChannels = info.Channels > 0 ? info.Channels : null,
        });
        if (decoder is IAudioSourceFormatAware aware)
        {
            aware.SetSourceFormat(
                info.SampleRate,
                info.Channels,
                info.BitsPerSample switch
                {
                    32 => SampleFormat.S32,
                    _ => SampleFormat.S16,
                });
        }

        int frameCount = 0;
        long totalSamples = 0;
        int sampleRate = 0;
        int channels = 0;
        SampleFormat format = default;
        var mono = new List<float>();

        void Consume(AudioFrame frame)
        {
            if (frameCount == 0)
            {
                sampleRate = frame.SampleRate;
                channels = frame.Channels;
                format = frame.SampleFormat;
            }
            float[] interleaved = MfTestEnvironment.ReadInterleaved(frame);
            for (int i = 0; i < frame.FrameCount; i++)
                mono.Add(interleaved[i * frame.Channels]);
            totalSamples += frame.FrameCount;
            frameCount++;
        }

        while (await demuxer.ReadPacketAsync(ct) is { } packet)
        {
            try
            {
                if (packet.TrackIndex != track.Index)
                    continue;
                if (await decoder.DecodeAsync(packet) is { } frame)
                {
                    try
                    {
                        Consume(frame);
                    }
                    finally
                    {
                        frame.Dispose();
                    }
                }
            }
            finally
            {
                packet.Dispose();
            }
        }
        while (await decoder.FlushAsync() is { } frame)
        {
            try
            {
                Consume(frame);
            }
            finally
            {
                frame.Dispose();
            }
        }

        frameCount.Should().BeGreaterThan(0);
        sampleRate.Should().Be(48000);
        channels.Should().Be(2);
        format.Should().Be(SampleFormat.S16);
        (totalSamples / 48000.0).Should().BeApproximately(12.0, 0.15);

        double sum = 0;
        for (int i = 0; i < mono.Count; i++)
            sum += (double)mono[i] * mono[i];
        Math.Sqrt(sum / mono.Count).Should().BeGreaterThan(0.01, "解码音频不能是静音");
    }
}
