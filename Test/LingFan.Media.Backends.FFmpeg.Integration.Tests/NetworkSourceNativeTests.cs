using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Sources;
using Microsoft.Extensions.DependencyInjection;

namespace LingFan.Media.Backends.FFmpeg.Integration.Tests;

/// <summary>
/// 网络源的原生集成测试：经本机回环 HTTP 服务提供入库 CC0 样本，覆盖 Range 定位、整链路播放与不可定位源的降级行为。
/// </summary>
[Collection(NativeMediaCollection.Name)]
public sealed class NetworkSourceNativeTests
{
    private readonly NativeMediaFixture _fixture;

    /// <summary>初始化测试实例。</summary>
    /// <param name="fixture">共享夹具。</param>
    public NetworkSourceNativeTests(NativeMediaFixture fixture) => _fixture = fixture;

    /// <summary>支持 Range 的 HTTP 源：解封装读取与中段定位经 Range 重开连接完成，定位落在目标前的关键帧。</summary>
    /// <returns>测试任务。</returns>
    [Fact]
    public async Task DemuxOverHttpRange_ReadsPacketsAndSeeksByRange()
    {
        NativeTestEnvironment.RequireLibraryDirectory();
        CancellationToken ct = TestContext.Current.CancellationToken;
        string path = NativeTestEnvironment.AssetPath("avsync_counter_12s_h264_aac.mp4");
        await using var server = new LocalRangeHttpServer(path, "video/mp4");
        var source = new NetworkMediaSource(server.Url, allowPrivateAddresses: true);

        IMediaStream stream = await _fixture.Services.GetRequiredService<IMediaStreamFactory>().CreateAsync(source, ct);
        IMediaDemuxer demuxer = _fixture.DemuxerFactory.Create(stream);
        try
        {
            await demuxer.OpenAsync(stream, ct);

            demuxer.Metadata.ContainerFormat.Should().Be(ContainerFormat.MP4);
            demuxer.Metadata.Duration.TotalSeconds.Should().BeApproximately(12.0, 0.25);
            demuxer.Tracks.Should().HaveCount(2);
            MediaTrack video = demuxer.Tracks.Single(t => t.Type == TrackType.Video);
            video.VideoCodec.Should().Be(VideoCodec.H264);
            video.VideoInfo!.Width.Should().Be(640);
            video.VideoInfo.Height.Should().Be(360);

            int videoPackets = 0;
            while (videoPackets < 30 && await demuxer.ReadPacketAsync(ct) is { } packet)
            {
                try
                {
                    if (packet.TrackIndex == video.Index)
                        videoPackets++;
                }
                finally
                {
                    packet.Dispose();
                }
            }
            videoPackets.Should().Be(30);

            (await demuxer.SeekAsync(TimeSpan.FromSeconds(9), ct)).Should().BeTrue();
            MediaPacket? firstVideo = await ReadNextVideoPacketAsync(demuxer, video.Index, ct);
            firstVideo.Should().NotBeNull();
            firstVideo!.KeyFrame.Should().BeTrue();
            firstVideo.Timestamp.Should().BeLessThanOrEqualTo(TimeSpan.FromSeconds(9));
            firstVideo.Timestamp.Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(8.0));
            firstVideo.Dispose();

            bool crossedTarget = false;
            while (await demuxer.ReadPacketAsync(ct) is { } packet)
            {
                try
                {
                    if (packet.TrackIndex != video.Index)
                        continue;
                    if (packet.Timestamp >= TimeSpan.FromSeconds(9))
                    {
                        crossedTarget = true;
                        break;
                    }
                }
                finally
                {
                    packet.Dispose();
                }
            }
            crossedTarget.Should().BeTrue("定位后应继续读到目标时间之后的画面");

            IReadOnlyList<LocalRangeHttpServer.RequestRecord> requests = server.Requests;
            requests.Should().Contain(r => r.Range != null && r.StatusCode == 206,
                "中段定位必须经 HTTP Range 请求并以 206 返回片段");
            requests.Should().OnlyContain(r => r.Method == "GET");
        }
        finally
        {
            demuxer.Dispose();
            stream.Close();
        }
    }

    /// <summary>经网络源的播放器整链路：Fastest 模式交付全部视频帧与约 12 秒音频并自然进入 Ended。</summary>
    /// <returns>测试任务。</returns>
    [Fact]
    public async Task Player_FastestPlaybackOverHttp_ReachesEndedWithAllFrames()
    {
        NativeTestEnvironment.RequireLibraryDirectory();
        CancellationToken ct = TestContext.Current.CancellationToken;
        string path = NativeTestEnvironment.AssetPath("avsync_counter_12s_h264_aac.mp4");
        await using var server = new LocalRangeHttpServer(path, "video/mp4");
        var source = new NetworkMediaSource(server.Url, allowPrivateAddresses: true);

        await using IMediaPlayer player = _fixture.CreatePlayer();
        player.Mode = ProcessingMode.Fastest;

        int videoFrames = 0;
        long audioSamples = 0;
        int errors = 0;
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.ErrorOccurred += (_, _) => Interlocked.Increment(ref errors);
        player.StateChanged += (_, e) =>
        {
            if (e.NewState == MediaState.Ended)
                ended.TrySetResult();
        };
        player.VideoFrameAvailable += _ => Interlocked.Increment(ref videoFrames);
        player.AudioDataAvailable += frame => Interlocked.Add(ref audioSamples, frame.FrameCount);

        await player.OpenAsync(source, ct);
        player.Duration.TotalSeconds.Should().BeApproximately(12.0, 0.25);
        player.Session!.VideoTracks.Should().HaveCount(1);
        player.Session.AudioTracks.Should().HaveCount(1);

        await player.PlayAsync();
        Task completed = await Task.WhenAny(ended.Task, Task.Delay(TimeSpan.FromSeconds(60), ct));
        completed.Should().BeSameAs(ended.Task, "网络源 Fastest 播放应在 60 秒内自然结束");

        player.State.Should().Be(MediaState.Ended);
        errors.Should().Be(0);
        player.VideoDroppedFrames.Should().Be(0);
        videoFrames.Should().Be(360);
        (Interlocked.Read(ref audioSamples) / 48000.0).Should().BeApproximately(12.0, 0.1);

        server.Requests.Should().OnlyContain(r => r.Method == "GET");
        server.Requests.Should().NotBeEmpty();
    }

    /// <summary>服务器不宣告 Accept-Ranges：流按顺序读完整段 TS，定位请求被拒绝返回 false 而不抛异常。</summary>
    /// <returns>测试任务。</returns>
    [Fact]
    public async Task NonSeekableServer_StreamsSequentially_AndSeekIsRejected()
    {
        NativeTestEnvironment.RequireLibraryDirectory();
        CancellationToken ct = TestContext.Current.CancellationToken;
        string path = NativeTestEnvironment.AssetPath("avsync_counter_12s_h264_aac.ts");
        await using var server = new LocalRangeHttpServer(path, "video/mp2t", supportsRange: false);
        var source = new NetworkMediaSource(server.Url, allowPrivateAddresses: true);

        IMediaStream stream = await _fixture.Services.GetRequiredService<IMediaStreamFactory>().CreateAsync(source, ct);
        IMediaDemuxer demuxer = _fixture.DemuxerFactory.Create(stream);
        try
        {
            await demuxer.OpenAsync(stream, ct);
            stream.CanSeek.Should().BeFalse("服务器未宣告 Accept-Ranges");
            demuxer.Metadata.ContainerFormat.Should().Be(ContainerFormat.TS);
            MediaTrack video = demuxer.Tracks.Single(t => t.Type == TrackType.Video);

            (await demuxer.SeekAsync(TimeSpan.FromSeconds(6), ct)).Should().BeFalse("不可定位源应返回 false 而非抛异常");

            int videoPackets = 0;
            while (await demuxer.ReadPacketAsync(ct) is { } packet)
            {
                try
                {
                    if (packet.TrackIndex == video.Index)
                        videoPackets++;
                }
                finally
                {
                    packet.Dispose();
                }
            }
            videoPackets.Should().Be(360);

            server.Requests.Should().NotBeEmpty();
            server.Requests.Should().OnlyContain(r => r.Range == null && r.StatusCode == 200);
        }
        finally
        {
            demuxer.Dispose();
            stream.Close();
        }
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
