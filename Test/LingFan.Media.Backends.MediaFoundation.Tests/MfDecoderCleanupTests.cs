using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.MediaFoundation.Decoders;

namespace LingFan.Media.Backends.MediaFoundation.Tests;

/// <summary>
/// MF 视频解码器关闭路径的资源清理测试：异步关闭必须与同步关闭一致，
/// 释放仍积压在解码器内部的输出帧及其帧资源。
/// </summary>
[Collection(MfCollection.Name)]
public sealed class MfDecoderCleanupTests
{
    private const string SampleFile = "avsync_counter_12s_h264_aac.mp4";

    private readonly MfFixture _fixture;

    /// <summary>初始化测试实例。</summary>
    /// <param name="fixture">共享夹具。</param>
    public MfDecoderCleanupTests(MfFixture fixture) => _fixture = fixture;

    /// <summary>
    /// 解码器仍持有积压输出帧时调用 DisposeAsync：排空成功后积压帧必须全部释放。
    /// 失败证明异步关闭遗漏了积压帧清理（帧资源与原生保活引用泄漏）。
    /// </summary>
    /// <returns>测试任务。</returns>
    [Fact]
    public async Task DisposeAsync_WithPendingBacklog_DisposesAllPendingFrames()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using MfDemuxSession session = await MfDemuxSession.OpenAsync(_fixture, SampleFile, ct);
        IMediaDemuxer demuxer = session.Demuxer;
        MediaTrack track = demuxer.Tracks.Single(t => t.Type == TrackType.Video);
        VideoTrackInfo info = track.VideoInfo!;

        var decoder = (MFVideoDecoder)_fixture.VideoDecoderFactory.Create(track.VideoCodec!.Value, new VideoSettings
        {
            CodecConfiguration = info.CodecConfiguration,
            TimeBase = info.TimeBase,
            Width = info.Width > 0 ? info.Width : null,
            Height = info.Height > 0 ? info.Height : null,
            EnableHardwareAcceleration = false,
        });

        try
        {
            // 单次 DecodeAsync 只取走一帧，多产出的帧积压在解码器内部；
            // 持续喂包直到形成积压（B 帧重排使单次输入可能产出多帧）。
            VideoFrame[] backlog = [];
            while (await demuxer.ReadPacketAsync(ct) is { } packet)
            {
                try
                {
                    if (packet.TrackIndex != track.Index)
                        continue;
                    if (await decoder.DecodeAsync(packet) is { } frame)
                        frame.Dispose();
                }
                finally
                {
                    packet.Dispose();
                }

                backlog = decoder.SnapshotPendingOutputs();
                if (backlog.Length >= 2)
                    break;
            }

            // 稳态未形成积压时，EOS DRAIN 一次性吐出 DPB 残留形成积压。
            if (backlog.Length < 2)
            {
                if (await decoder.FlushAsync() is { } flushed)
                    flushed.Dispose();
                backlog = decoder.SnapshotPendingOutputs();
            }

            backlog.Should().NotBeEmpty("关闭前必须存在积压帧，否则本测试未覆盖目标路径");
            backlog.Should().OnlyContain(f => !f.IsDisposed);

            await decoder.DisposeAsync();

            backlog.Should().OnlyContain(f => f.IsDisposed, "异步关闭必须释放全部积压帧（与同步关闭一致）");
        }
        finally
        {
            decoder.Dispose();
        }
    }
}
