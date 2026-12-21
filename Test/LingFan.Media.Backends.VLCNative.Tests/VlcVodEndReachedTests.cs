using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.VLCNative;
using LingFan.Media.Backends.VLCNative.Demuxer;
using LingFan.Media.Extensions;
using LingFan.Media.Sources;
using Microsoft.Extensions.DependencyInjection;

namespace LingFan.Media.Backends.VLCNative.Tests;

/// <summary>
/// VLC 原生 VOD 自然结束（EndReached）探针：真实 libvlc 打开 12 秒样本并连续拉包，
/// 自然播完时 ReadPacketAsync 必须返回 null（通道完成）；结束前已到达的音频抖动缓冲须全部转交，
/// 且自然结束后的定位回跳应重新产出包（重播编排依赖）。
/// </summary>
/// <remarks>
/// libvlc 运行时由 VideoLAN.LibVLC.Windows 随测试输出自带；非 Windows 平台门控跳过。
/// </remarks>
public sealed class VlcVodEndReachedTests
{
    private const string SampleFile = "avsync_counter_12s_h264_aac.mp4";
    private const string RequiredVariable = "LINGFAN_VLC_REQUIRED";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// 自然播完：持续拉包直到 ReadPacketAsync 返回 null。失败（超时）证明 EndReached 未转为 EOS，
    /// 上游永等读包、无法进入 Ended。同时断言已到达的音频全部转交（总采样时长不短于样本时长）。
    /// </summary>
    [Fact]
    public async Task ReadPacketAsync_NaturalEnd_CompletesChannelsAfterForwardingQueuedAudio()
    {
        RequireLibVlc();
        var (demuxer, stream) = await OpenSampleAsync();
        try
        {
            var vlc = (VLCNativeDemuxer)demuxer;
            var result = await DrainAsync(vlc, TimeSpan.FromSeconds(15));
            result.VideoPackets.Should().BeGreaterThan(0);
            result.AudioPackets.Should().BeGreaterThan(0);
            double audioSeconds = result.AudioSeconds;
            double mediaSeconds = vlc.Metadata.Duration.TotalSeconds;
            audioSeconds.Should().BeGreaterThanOrEqualTo(mediaSeconds - 0.5,
                $"自然结束前已到达的音频须全部转交（收到音频 {audioSeconds:F2}s，样本时长 {mediaSeconds:F2}s）");
        }
        finally
        {
            demuxer.Dispose();
            stream.Close();
        }
    }

    /// <summary>
    /// 自然结束后的定位回跳：通道已为 EOS 完成，SeekAsync(0) 须重建可写通道并重新产出包。
    /// 失败证明重播在 VLC 原生后端上永远读不到新包。
    /// </summary>
    [Fact]
    public async Task SeekAsync_AfterNaturalEnd_ProducesPacketsAgain()
    {
        RequireLibVlc();
        var (demuxer, stream) = await OpenSampleAsync();
        try
        {
            var vlc = (VLCNativeDemuxer)demuxer;
            _ = await DrainAsync(vlc, TimeSpan.FromSeconds(15));

            (await vlc.SeekAsync(TimeSpan.Zero, Ct)).Should().BeTrue();

            var replay = await DrainAsync(vlc, TimeSpan.FromSeconds(15));
            replay.VideoPackets.Should().BeGreaterThan(0, "回跳重播后须重新产出视频包");
            replay.AudioPackets.Should().BeGreaterThan(0, "回跳重播后须重新产出音频包");
        }
        finally
        {
            demuxer.Dispose();
            stream.Close();
        }
    }

    private sealed record DrainResult(int AudioPackets, int VideoPackets, long AudioSamples, int AudioRate, double AudioSeconds);

    private static async Task<DrainResult> DrainAsync(VLCNativeDemuxer vlc, TimeSpan timeout)
    {
        int audioPackets = 0, videoPackets = 0;
        long audioSamples = 0;
        int audioRate = 0;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(timeout);
        try
        {
            while (true)
            {
                MediaPacket? packet = await vlc.ReadPacketAsync(cts.Token);
                if (cts.IsCancellationRequested)
                    throw new TimeoutException($"ReadPacketAsync 在 {timeout.TotalSeconds}s 内未返回 null（未收到 EOS）：audio={audioPackets} video={videoPackets}");
                if (packet is null)
                    break;
                using (packet)
                {
                    if (packet.SampleRate > 0)
                    {
                        audioPackets++;
                        // amem 固定 S16 交织：每采样帧 = 声道数 × 2 字节。
                        audioSamples += packet.Data.Length / (packet.Channels * 2);
                        if (audioRate == 0) audioRate = packet.SampleRate;
                    }
                    else
                    {
                        videoPackets++;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
        {
            throw new TimeoutException($"ReadPacketAsync 在 {timeout.TotalSeconds}s 内未返回 null（未收到 EOS）：audio={audioPackets} video={videoPackets}");
        }
        double seconds = audioRate > 0 ? (double)audioSamples / audioRate : 0;
        return new DrainResult(audioPackets, videoPackets, audioSamples, audioRate, seconds);
    }

    private static async Task<(IMediaDemuxer Demuxer, IMediaStream Stream)> OpenSampleAsync()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLingFanMedia().AddVLCNative(o => o.EnableHardwareDecoding = false);
        await using var sp = services.BuildServiceProvider();
        var streamFactory = sp.GetRequiredService<IMediaStreamFactory>();
        var demuxerFactory = sp.GetServices<IMediaDemuxerFactory>().OfType<VLCNativeDemuxerFactory>().Single();
        var source = new FileMediaSource(AssetPath(SampleFile));
        IMediaStream stream = streamFactory.Create(source);
        IMediaDemuxer demuxer = demuxerFactory.Create(stream);
        await demuxer.OpenAsync(stream, Ct);
        return (demuxer, stream);
    }

    private static string AssetPath(string fileName)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Assets", fileName);
        if (!File.Exists(path))
            throw new FileNotFoundException($"入库测试样本缺失：{fileName}", path);
        return path;
    }

    private static void RequireLibVlc()
    {
        try
        {
            using var probe = new LingFan.Media.Backends.VLCNative.Interop.LibVlcInstance();
        }
        catch (Exception ex) when (ex is DllNotFoundException or InvalidOperationException)
        {
            string reason = $"libvlc 运行时不可用（本平台无对应原生包）：{ex.Message}";
            if (string.Equals(Environment.GetEnvironmentVariable(RequiredVariable), "1", StringComparison.Ordinal))
                throw new InvalidOperationException(reason);
            Assert.Skip(reason);
        }
    }
}
