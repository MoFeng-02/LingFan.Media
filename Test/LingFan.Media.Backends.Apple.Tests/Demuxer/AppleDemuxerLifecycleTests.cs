using System.Diagnostics;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.Apple.Demuxer;
using LingFan.Media.Sources;
using Microsoft.Extensions.Logging.Abstractions;

namespace LingFan.Media.Backends.Apple.Tests.Demuxer;

/// <summary>真实 AVAssetReader 上的重复打开、定位与释放回归。</summary>
public sealed class AppleDemuxerLifecycleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ReopenSeekAndRepeatedClose_ReleaseRealReaderWithoutBlocking()
    {
        string file = Environment.GetEnvironmentVariable("LINGFAN_APPLE_TEST_MEDIA")
            ?? Path.Combine(FindRepositoryRoot(), "Resources", "Video", "m1.mp4");
        if (!OperatingSystem.IsMacOS() || !File.Exists(file)) return;

        var backend = new AppleBackend(new AppleOptions(), NullLoggerFactory.Instance);
        var demuxer = new AppleDemuxer(backend, NullLogger<AppleDemuxer>.Instance);
        var source = new FileMediaSource(file);
        var stream = new FileMediaStream(source);
        var reopenedStream = new FileMediaStream(source);
        var sw = Stopwatch.StartNew();

        await demuxer.OpenAsync(stream, Ct);
        (await ReadAndDisposeAsync(demuxer)).Should().BeGreaterThan(0);
        (await demuxer.SeekAsync(TimeSpan.FromSeconds(8), Ct)).Should().BeTrue();

        await demuxer.OpenAsync(reopenedStream, Ct);
        (await ReadAndDisposeAsync(demuxer)).Should().BeGreaterThan(0);
        demuxer.Close();
        demuxer.Close();
        await demuxer.DisposeAsync();
        await demuxer.DisposeAsync();
        demuxer.Dispose();
        stream.Close();
        reopenedStream.Close();

        sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(15),
            "真实重复打开、定位与重复释放不得出现无界等待");
    }

    private static async Task<int> ReadAndDisposeAsync(IMediaDemuxer demuxer)
    {
        int count = 0;
        for (int i = 0; i < 4; i++)
        {
            MediaPacket? packet = await demuxer.ReadPacketAsync(Ct);
            if (packet is null) break;
            count++;
            packet.Dispose();
        }
        return count;
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "global.json"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("未找到仓库根目录。");
    }
}
