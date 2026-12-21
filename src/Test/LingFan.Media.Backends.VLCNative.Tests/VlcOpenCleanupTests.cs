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
/// VLC 打开失败回滚探针：OpenAsync 在已开始播放后取消，Dispose 必须回收已取得的原生播放器。
/// </summary>
/// <remarks>
/// <para>失效面：_opened 仅在 Open 末尾置真，Close 若按它早退，中途失败会留下存活的原生播放器——
/// VLC 继续解码、占用流，media/player 句柄与 imem GCHandle 泄漏。</para>
/// <para>证据取内部时钟：句柄已释放读 -1，泄漏的播放器时钟继续推进。
/// libvlc 运行时由 VideoLAN.LibVLC.Windows 随测试输出自带；非 Windows 平台门控跳过。</para>
/// </remarks>
public sealed class VlcOpenCleanupTests
{
    private const string SampleFile = "avsync_counter_12s_h264_aac.mp4";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>已开始播放后取消打开：Dispose 后原生播放器必须已释放（内部时钟读 -1）。</summary>
    /// <returns>测试任务。</returns>
    [Fact]
    public async Task OpenAsync_CancelledAfterPlaybackStarted_DisposeReleasesNativePlayer()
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
            var vlc = (VLCNativeDemuxer)demuxer;
            using var openCts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            Task openTask = demuxer.OpenAsync(stream, openCts.Token);

            // 等到播放器确已创建（get_time 脱离 -1）再取消：此刻处于格式协商等待窗口，
            // media/player 已创建且已调用 play，正是「_opened 尚为 false 但资源已取得」的状态。
            await WaitUntilAsync(() => vlc.CurrentTimeMs >= 0, 8000);
            openCts.Cancel();
            Func<Task> act = () => openTask;
            await act.Should().ThrowAsync<OperationCanceledException>();

            demuxer.Dispose();

            vlc.CurrentTimeMs.Should().Be(-1, "中途失败的打开不得遗留原生播放器");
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
            throw new FileNotFoundException($"入库测试样本缺失：{fileName}");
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
            if (string.Equals(Environment.GetEnvironmentVariable("LINGFAN_VLC_REQUIRED"), "1", StringComparison.Ordinal))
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
