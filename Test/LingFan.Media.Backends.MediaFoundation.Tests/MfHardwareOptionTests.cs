using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using LingFan.Media.Sources;
using Microsoft.Extensions.DependencyInjection;

namespace LingFan.Media.Backends.MediaFoundation.Tests;

/// <summary>
/// 后端级硬件开关（<see cref="MediaFoundationOptions.EnableHardwareDecoding"/> /
/// <see cref="MediaFoundationOptions.EnableDxva"/>）的集成测试：任一关闭后，
/// 即便会话允许硬件加速，MF 解封装也不挂 D3D 管理器、解码器也不启用 DXVA。
/// </summary>
[Collection(MfCollection.Name)]
public sealed class MfHardwareOptionTests
{
    private const string SampleFile = "avsync_counter_12s_h264_aac.mp4";

    /// <summary>关闭后端任一硬件开关：视频包为压缩裸流，且解码器自报非硬解。</summary>
    /// <param name="enableHardwareDecoding">后端总开关。</param>
    /// <param name="enableDxva">DXVA 开关。</param>
    /// <returns>测试任务。</returns>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task BackendHardwareDisabled_ForcesSoftwarePath(bool enableHardwareDecoding, bool enableDxva)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServiceProvider services = BuildProvider(enableHardwareDecoding, enableDxva);
        var streamFactory = services.GetRequiredService<IMediaStreamFactory>();
        var demuxerFactory = services.GetServices<IMediaDemuxerFactory>().Single();
        var decoderFactory = services.GetServices<IVideoDecoderFactory>().Single();

        IMediaStream stream = streamFactory.Create(new FileMediaSource(MfTestEnvironment.AssetPath(SampleFile)));
        IMediaDemuxer demuxer = demuxerFactory.Create(stream);
        try
        {
            await demuxer.OpenAsync(stream, ct);
            MediaTrack video = demuxer.Tracks.Single(t => t.Type == TrackType.Video);
            VideoTrackInfo info = video.VideoInfo!;

            // 1) 解封装：不挂 D3D 管理器 → 视频输出压缩裸流（无 DecodedFrameResource、Data 非空）。
            int videoPackets = 0;
            while (await demuxer.ReadPacketAsync(ct) is { } packet)
            {
                try
                {
                    if (packet.TrackIndex != video.Index)
                        continue;
                    packet.DecodedFrameResource.Should().BeNull("关闭后端硬解后 SourceReader 不得再做解码一体");
                    packet.Data.Length.Should().BeGreaterThan(0, "视频应为压缩裸流");
                    videoPackets++;
                    if (videoPackets >= 5)
                        break;
                }
                finally
                {
                    packet.Dispose();
                }
            }
            videoPackets.Should().Be(5);

            // 2) 解码器：会话级允许硬解（EnableHardwareAcceleration=true），但后端开关关闭 → 不启用 DXVA。
            using IVideoDecoder decoder = decoderFactory.Create(video.VideoCodec!.Value, new VideoSettings
            {
                CodecConfiguration = info.CodecConfiguration,
                TimeBase = info.TimeBase,
                Width = info.Width > 0 ? info.Width : null,
                Height = info.Height > 0 ? info.Height : null,
                EnableHardwareAcceleration = true,
            });
            decoder.IsHardwareAccelerated.Should().BeFalse("后端硬件开关关闭时解码器不得启用 DXVA");
        }
        finally
        {
            demuxer.Dispose();
            stream.Close();
        }
    }

    private static ServiceProvider BuildProvider(bool enableHardwareDecoding, bool enableDxva)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        // 会话级仍允许硬件：证明是后端开关在起作用。
        services.Configure<MediaPlayerOptions>(o => o.EnableHardwareAcceleration = true);
        services.AddLingFanMedia()
            .AddMediaFoundation(o =>
            {
                o.EnableHardwareDecoding = enableHardwareDecoding;
                o.EnableDxva = enableDxva;
            })
            .AddHeadlessRenderer()
            .AddSilentAudioOutput();
        return services.BuildServiceProvider();
    }
}
