using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Sources;
using Microsoft.Extensions.DependencyInjection;

namespace LingFan.Media.Backends.FFmpeg.Integration.Tests;

/// <summary>
/// 公网 HTTPS 媒体源测试（默认关闭，CI 置 <c>LINGFAN_PUBLIC_NETWORK_TESTS=1</c> 开启）：
/// 对上游公开样本走真实 DNS/TLS/Range，断言从宽（只校验能打开、能读、能定位），带重试吸收公网抖动。
/// </summary>
[Collection(NativeMediaCollection.Name)]
public sealed class PublicNetworkSourceTests
{
    private const string PublicNetworkTestsVariable = "LINGFAN_PUBLIC_NETWORK_TESTS";
    private const string SampleUrl = "https://mdn.github.io/shared-assets/videos/flower.mp4";
    private const int MaxAttempts = 3;

    private readonly NativeMediaFixture _fixture;

    /// <summary>初始化测试实例。</summary>
    /// <param name="fixture">共享夹具。</param>
    public PublicNetworkSourceTests(NativeMediaFixture fixture) => _fixture = fixture;

    /// <summary>公网样本经 HTTPS 打开、读取若干视频包，并经 Range 定位到中段后继续读到目标之后。</summary>
    /// <returns>测试任务。</returns>
    [Fact]
    public async Task PublicHttpsSample_OpensReadsAndSeeksByRange()
    {
        NativeTestEnvironment.RequireLibraryDirectory();
        if (!string.Equals(Environment.GetEnvironmentVariable(PublicNetworkTestsVariable), "1", StringComparison.Ordinal))
            Assert.Skip($"公网网络测试默认关闭：置 {PublicNetworkTestsVariable}=1 开启。");

        CancellationToken ct = TestContext.Current.CancellationToken;
        Exception? lastFailure = null;
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            try
            {
                await RunOnceAsync(ct);
                return;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                lastFailure = ex;
                if (attempt < MaxAttempts)
                    await Task.Delay(TimeSpan.FromSeconds(2 * attempt), ct);
            }
        }
        throw new InvalidOperationException($"公网 HTTPS 媒体源测试重试 {MaxAttempts} 次仍失败。", lastFailure);
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        var source = new NetworkMediaSource(
            SampleUrl,
            timeout: TimeSpan.FromSeconds(20),
            readTimeout: TimeSpan.FromSeconds(15));

        IMediaStream stream = await _fixture.Services.GetRequiredService<IMediaStreamFactory>().CreateAsync(source, ct);
        IMediaDemuxer demuxer = _fixture.DemuxerFactory.Create(stream);
        try
        {
            await demuxer.OpenAsync(stream, ct);
            demuxer.Metadata.ContainerFormat.Should().Be(ContainerFormat.MP4);
            demuxer.Metadata.Duration.TotalSeconds.Should().BeGreaterThan(3.0);

            MediaTrack video = demuxer.Tracks.Single(t => t.Type == TrackType.Video);
            video.VideoCodec.Should().Be(VideoCodec.H264);
            video.VideoInfo.Should().NotBeNull();
            video.VideoInfo!.Width.Should().BeGreaterThan(0);

            // 从宽：读到若干视频包即可证明数据通路。
            int videoPackets = 0;
            while (videoPackets < 5 && await demuxer.ReadPacketAsync(ct) is { } packet)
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
            videoPackets.Should().Be(5);

            // Range 定位：接受即成功；落点精度由容器/服务器决定，只要求后续能读到目标时间之后。
            TimeSpan target = TimeSpan.FromSeconds(2);
            (await demuxer.SeekAsync(target, ct)).Should().BeTrue("上游样本支持 HTTP Range 定位");
            bool crossedTarget = false;
            while (await demuxer.ReadPacketAsync(ct) is { } packet)
            {
                try
                {
                    if (packet.TrackIndex == video.Index && packet.Timestamp >= target)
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
            crossedTarget.Should().BeTrue("定位后应能读到目标时间之后的视频包");
        }
        finally
        {
            demuxer.Dispose();
            stream.Close();
        }
    }
}
