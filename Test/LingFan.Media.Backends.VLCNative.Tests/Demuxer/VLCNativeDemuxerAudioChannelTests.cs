using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.VLCNative.Demuxer;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Backends.VLCNative.Tests;

/// <summary>
/// VLC 音频通道背压探针：不加载原生 libvlc，验证音频通道满时写入等待容量、不静默丢弃最旧 PCM，
/// 抖动缓冲溢出时保留可观测计数与限频告警；视频通道仍允许 DropOldest。
/// </summary>
public sealed class VLCNativeDemuxerAudioChannelTests
{
    private const int AudioChannelCapacity = 256;
    private const int VideoChannelCapacity = 96;
    private const int AudioSampleRate = 48000;
    private const int AudioChannels = 2;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>音频通道满时 TryWrite 失败、WriteAsync 等待，腾出容量后按原顺序交付全部包。</summary>
    [Fact]
    public async Task AudioChannel_WhenFull_WriteWaitsAndPreservesQueuedAudio()
    {
        Channel<MediaPacket> channel = VLCNativeDemuxer.CreateAudioChannel();
        var packets = new List<MediaPacket>();
        try
        {
            for (int i = 0; i < AudioChannelCapacity; i++)
            {
                var packet = CreatePacket(i);
                packets.Add(packet);
                channel.Writer.TryWrite(packet).Should().BeTrue($"容量 {AudioChannelCapacity} 内第 {i} 个包应可写入");
            }

            var extra = CreatePacket(AudioChannelCapacity);
            packets.Add(extra);

            channel.Writer.TryWrite(extra).Should().BeFalse("音频通道满时 TryWrite 必须失败，不能静默丢弃最旧音频");

            ValueTask write = channel.Writer.WriteAsync(extra, Ct);
            await Task.Delay(50, Ct);
            write.IsCompleted.Should().BeFalse("音频通道满时 WriteAsync 应等待容量而不是立即完成");

            channel.Reader.TryRead(out MediaPacket? first).Should().BeTrue();
            first!.Timestamp.Should().Be(packets[0].Timestamp, "等待容量期间不得丢弃最旧音频包");
            first.Dispose();

            await write.AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);

            var remaining = new List<MediaPacket>();
            while (channel.Reader.TryRead(out var p))
                remaining.Add(p);

            remaining.Should().HaveCount(AudioChannelCapacity, "已取走首包后，其余包与等待写入的包都应保留");
            remaining[0].Timestamp.Should().Be(packets[1].Timestamp);
            remaining[^1].Timestamp.Should().Be(extra.Timestamp);

            foreach (var p in remaining)
                p.Dispose();
        }
        finally
        {
            channel.Writer.TryComplete();
            while (channel.Reader.TryRead(out var leftover))
                leftover.Dispose();
            foreach (var p in packets)
                p.Dispose();
        }
    }

    /// <summary>视频通道保持可丢：满时写入成功并淘汰最旧帧。</summary>
    [Fact]
    public void VideoChannel_WhenFull_DropsOldest()
    {
        Channel<MediaPacket> channel = VLCNativeDemuxer.CreateVideoChannel();
        var packets = new List<MediaPacket>();
        try
        {
            for (int i = 0; i < VideoChannelCapacity; i++)
            {
                var packet = CreatePacket(i);
                packets.Add(packet);
                channel.Writer.TryWrite(packet).Should().BeTrue();
            }

            var extra = CreatePacket(VideoChannelCapacity);
            packets.Add(extra);

            channel.Writer.TryWrite(extra).Should().BeTrue("视频通道满时允许丢弃最旧帧继续写入");

            var remaining = new List<MediaPacket>();
            while (channel.Reader.TryRead(out var p))
                remaining.Add(p);

            remaining.Should().HaveCount(VideoChannelCapacity);
            remaining[0].Timestamp.Should().Be(packets[1].Timestamp, "DropOldest 应淘汰最旧视频帧");
            remaining[^1].Timestamp.Should().Be(extra.Timestamp);

            foreach (var p in remaining)
                p.Dispose();
        }
        finally
        {
            channel.Writer.TryComplete();
            while (channel.Reader.TryRead(out var leftover))
                leftover.Dispose();
            foreach (var p in packets)
                p.Dispose();
        }
    }

    /// <summary>
    /// 超过音频通道容量的连续投递在自然结束后必须全部按序读出：
    /// 通道满时释放线程等待容量而不是丢弃，EndReached 仍会等抖动缓冲排空后再完成通道。
    /// </summary>
    [Fact]
    public async Task AudioBurst_OverChannelCapacity_AllPacketsDeliveredInOrder()
    {
        using var demuxer = new VLCNativeDemuxer(Microsoft.Extensions.Logging.Abstractions.NullLogger<VLCNativeDemuxer>.Instance);
        ConfigureAudio(demuxer);

        const int packetCount = AudioChannelCapacity + 44;
        nint samples = Marshal.AllocHGlobal(AudioChannels * 2);
        try
        {
            Marshal.Copy(new byte[AudioChannels * 2], 0, samples, AudioChannels * 2);
            for (int i = 0; i < packetCount; i++)
                InvokeAudioPlay(demuxer, samples, count: 1);
        }
        finally
        {
            Marshal.FreeHGlobal(samples);
        }

        RaiseEndReached(demuxer);

        var received = new List<MediaPacket>();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            while (true)
            {
                MediaPacket? packet = await demuxer.ReadPacketAsync(timeoutCts.Token);
                if (packet is null)
                    break;
                received.Add(packet);
            }
        }
        finally
        {
            foreach (var p in received)
                p.Dispose();
        }

        received.Should().HaveCount(packetCount, "音频通道满后等待容量，所有已投递音频包都必须保留");
        for (int i = 0; i < packetCount; i++)
        {
            received[i].Timestamp.Should().Be(
                TimeSpan.FromTicks((long)i * TimeSpan.TicksPerSecond / AudioSampleRate),
                $"第 {i} 个音频包的流内时间戳须连续无缺口");
        }
    }

    /// <summary>抖动缓冲超过上限时作为最后防线丢弃最旧音频，但必须累计计数并留下限频告警日志。</summary>
    [Fact]
    public void AudioJitterOverflow_RecordsDropCountAndLogsWarning()
    {
        var logger = new RecordingLogger();
        using var demuxer = new VLCNativeDemuxer(logger);
        ConfigureAudio(demuxer);

        nint samples = Marshal.AllocHGlobal(AudioChannels * 2);
        try
        {
            Marshal.Copy(new byte[AudioChannels * 2], 0, samples, AudioChannels * 2);
            // 音频通道容量 256 包、抖动缓冲上限 2000 包、释放线程至多再持有一包在途：
            // 投递量超过三者之和即可确定触发溢出丢弃。
            for (int i = 0; i < AudioChannelCapacity + 2000 + 200; i++)
                InvokeAudioPlay(demuxer, samples, count: 1);
        }
        finally
        {
            Marshal.FreeHGlobal(samples);
        }

        demuxer.AudioJitterOverflowDrops.Should().BeGreaterThan(0, "抖动缓冲溢出丢弃必须可观测计数");
        logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning, "抖动缓冲溢出必须留下告警日志");
    }

    private static MediaPacket CreatePacket(int index) =>
        new(trackIndex: 1,
            data: new byte[4],
            timestamp: TimeSpan.FromMilliseconds(index),
            duration: TimeSpan.Zero,
            keyFrame: true,
            sampleRate: AudioSampleRate,
            channels: AudioChannels,
            format: SampleFormat.S16);

    private static void ConfigureAudio(VLCNativeDemuxer demuxer)
    {
        const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
        Type type = typeof(VLCNativeDemuxer);
        type.GetField("_audioTrackIndex", Flags)!.SetValue(demuxer, 1);
        type.GetField("_audioSampleRate", Flags)!.SetValue(demuxer, AudioSampleRate);
        type.GetField("_audioChannels", Flags)!.SetValue(demuxer, AudioChannels);
    }

    private static void InvokeAudioPlay(VLCNativeDemuxer demuxer, nint samples, uint count)
    {
        MethodInfo method = typeof(VLCNativeDemuxer).GetMethod("OnAudioPlay", BindingFlags.Instance | BindingFlags.NonPublic)!;
        method.Invoke(demuxer, new object[] { IntPtr.Zero, samples, count, 0L });
    }

    private static void RaiseEndReached(VLCNativeDemuxer demuxer)
    {
        nint args = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            Marshal.WriteInt32(args, LingFan.Media.Backends.VLCNative.Interop.LibVlcTypes.EventMediaPlayerEndReached);
            demuxer.OnMediaPlayerEvent(args, IntPtr.Zero);
        }
        finally
        {
            Marshal.FreeHGlobal(args);
        }
    }

    private sealed class RecordingLogger : ILogger<VLCNativeDemuxer>
    {
        private readonly List<(LogLevel Level, string Message)> _entries = new();

        public IReadOnlyList<(LogLevel Level, string Message)> Entries
        {
            get { lock (_entries) return _entries.ToArray(); }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (_entries)
                _entries.Add((logLevel, formatter(state, exception)));
        }
    }
}
