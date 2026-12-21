using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.VLCNative;
using LingFan.Media.Backends.VLCNative.Demuxer;
using LingFan.Media.Backends.VLCNative.Interop;
using LingFan.Media.Extensions;
using LingFan.Media.Sources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Backends.VLCNative.Tests;

/// <summary>
/// VLC 暂停透传探针：真实 libvlc 解码入库 CC0 样本，验证 SetPaused 冻结/恢复内部播放时钟。
/// </summary>
/// <remarks>
/// <para>失效面：VLC 内部时钟自走，暂停不透传则暂停期继续解码（视频通道 DropOldest 丢帧）、
/// 恢复时时间线跳前。断言以内部时钟为证据：amem 音频回调即时返回，VLC 内部解码按突发推进
/// （实时节流在后端音频释放线程），通道交付受缓冲 confound，时钟才是暂停语义的权威观测点。</para>
/// <para>libvlc 运行时由 VideoLAN.LibVLC.Windows 随测试输出自带；非 Windows 平台门控跳过。</para>
/// </remarks>
public sealed class VlcPausePassthroughTests
{
    private const string SampleFile = "avsync_counter_12s_h264_aac.mp4";

    /// <summary>置 1 表示 libvlc 缺席时测试必须失败而不是跳过。</summary>
    public const string RequiredVariable = "LINGFAN_VLC_REQUIRED";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>暂停冻结内部时钟，恢复后时钟自暂停点继续推进。</summary>
    [Fact]
    public async Task SetPaused_FreezesInternalClockAndResumeAdvances()
    {
        RequireLibVlc();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLingFanMedia().AddVLCNative(o => o.EnableHardwareDecoding = false);
        await using var sp = services.BuildServiceProvider();

        var streamFactory = sp.GetRequiredService<IMediaStreamFactory>();
        var demuxerFactory = sp.GetServices<IMediaDemuxerFactory>().OfType<VLCNativeDemuxerFactory>().Single();
        var source = new FileMediaSource(AssetPath(SampleFile));
        IMediaStream stream = streamFactory.Create(source);
        IMediaDemuxer demuxer = demuxerFactory.Create(stream);
        try
        {
            await demuxer.OpenAsync(stream, Ct);
            var vlc = (VLCNativeDemuxer)demuxer;

            // 紧接 Open 暂停：抢在突发解码推进之前冻结内部时钟
            ((IPausableDemuxer)vlc).SetPaused(true);
            await Task.Delay(300, Ct);
            long t1 = vlc.CurrentTimeMs;
            await Task.Delay(500, Ct);
            long t2 = vlc.CurrentTimeMs;
            Math.Abs(t2 - t1).Should().BeLessThanOrEqualTo(100, "暂停后内部时钟必须冻结");

            // 恢复：时钟自暂停点继续推进（缺陷态下若已突发到流末，恢复后时钟不再推进）
            ((IPausableDemuxer)vlc).SetPaused(false);
            await WaitUntilAsync(() => vlc.CurrentTimeMs >= t1 + 500, 8000);
        }
        finally
        {
            demuxer.Dispose();
            stream.Close();
        }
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
            using var probe = new LibVlcInstance();
        }
        catch (Exception ex) when (ex is DllNotFoundException or InvalidOperationException)
        {
            string reason = $"libvlc 运行时不可用（本平台无对应原生包）：{ex.Message}";
            if (string.Equals(Environment.GetEnvironmentVariable(RequiredVariable), "1", StringComparison.Ordinal))
                throw new InvalidOperationException(reason);
            Assert.Skip(reason);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs)
                throw new TimeoutException($"条件在 {timeoutMs}ms 内未满足");
            await Task.Delay(20, Ct);
        }
    }
}
