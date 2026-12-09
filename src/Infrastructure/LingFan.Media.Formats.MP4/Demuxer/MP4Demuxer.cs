using LingFan.Media.Formats.MP4.Container;
using LingFan.Media.Formats.MP4.Tracks;

namespace LingFan.Media.Formats.MP4.Demuxer;

/// <summary>
/// MP4（ISO BMFF）解封装器：非分片 MP4/M4V/MOV 的视频轨解封装。
/// </summary>
/// <remarks>
/// <para><b>职责边界</b>：只做容器->压缩 packet 的拆解，不触碰任何解码器/原生库。
/// 实现依据 ISO/IEC 14496-12 公开标准；采样字节原样交付（avcC 长度前缀不转 Annex-B，
/// 解码器按 CodecConfiguration 自判形态）。</para>
/// <para><b>fail-closed</b>：不支持/损坏的容器形态在 OpenAsync 显式抛
/// <see cref="NotSupportedException"/>，由回退中间件交其他解封装后端，不静默放过。</para>
/// <para><b>线程语义</b>：OpenAsync 后 Tracks/Metadata 只读可跨线程；
/// ReadPacketAsync/SeekAsync 不可并发（契约口径）。读取为真 I/O 异步。</para>
/// <para>分部划分：本文件为生命周期与打开；Read 分部管顺序读取；Seek 分部管定位。</para>
/// </remarks>
internal sealed partial class MP4Demuxer : IMediaDemuxer
{
    private readonly ILogger<MP4Demuxer> _logger;
    private IMediaStream? _stream;
    private IReadOnlyList<VideoTrack> _videoTracks = Array.Empty<VideoTrack>();
    private MediaTrack[] _publicTracks = Array.Empty<MediaTrack>();
    private bool _opened;
    private bool _closed;
    private bool _disposed;

    // 多轨归并游标：每轨下一待交付采样的解码序下标；全局按 DTS 最早者交付（跨轨时间可比：
    // 各轨时间戳已折算到统一 ticks 域）。当前通常单视频轨，归并逻辑保持通用。
    private int[] _cursors = Array.Empty<int>();

    /// <summary>以日志器构造（工厂每次播放新建）。</summary>
    /// <param name="logger">日志器。</param>
    public MP4Demuxer(ILogger<MP4Demuxer> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc/>
    public IReadOnlyList<MediaTrack> Tracks => _publicTracks;

    /// <inheritdoc/>
    public MediaMetadata Metadata { get; private set; } = new();

    /// <inheritdoc/>
    public async Task OpenAsync(IMediaStream stream, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(stream);
        if (_opened) throw new InvalidOperationException("解封装器已打开。");

        // 新会话开始即清空上一会话的轨道与元数据：解析失败时不得暴露上一会话的陈旧数据。
        _videoTracks = Array.Empty<VideoTrack>();
        _publicTracks = Array.Empty<MediaTrack>();
        _cursors = Array.Empty<int>();
        Metadata = new MediaMetadata();
        _closed = false;

        await stream.ConnectAsync(ct).ConfigureAwait(false);
        var moov = await MoovParser.ParseAsync(stream, ct).ConfigureAwait(false);
        _videoTracks = TrackBuilder.BuildVideoTracks(moov);
        _publicTracks = _videoTracks.Select(t => t.Track).ToArray();
        _cursors = new int[_videoTracks.Count];

        double ticksPerUnit = (double)TimeSpan.TicksPerSecond / moov.Header.Timescale;
        Metadata = new MediaMetadata
        {
            Duration = TimeSpan.FromTicks(TrackBuilder.ToTicksChecked(moov.Header.Duration * ticksPerUnit, "影片时长")),
            ContainerFormat = ContainerFormat.MP4,
        };
        _stream = stream;
        _opened = true;
        _logger.LogInformation("MP4 打开成功: {Count} 条视频轨, 时长 {Duration}", _videoTracks.Count, Metadata.Duration);
    }

    /// <inheritdoc/>
    /// <remarks>未打开时返回 false（本实现采用契约允许的「返回 false」形态，不抛时机异常）。</remarks>
    public Task InitializeAsync(CancellationToken ct = default)
    {
        // 打开即完成初始化（OpenAsync 承担探测与建索引）；本方法为契约占位，无额外工作。
        ct.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public void Close()
    {
        if (_closed) return;
        _closed = true;
        _opened = false;
        // 流的生命周期归调用方（MediaPlayer 释放链），此处只断开引用不关流。
        _stream = null;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Close();
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>取已打开的流；未打开/已关闭/已释放时按契约抛。</summary>
    /// <exception cref="ObjectDisposedException">已释放。</exception>
    /// <exception cref="InvalidOperationException">尚未打开或已关闭。</exception>
    private IMediaStream RequireOpenStream()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_opened || _stream == null)
            throw new InvalidOperationException("解封装器尚未打开或已关闭。");
        return _stream;
    }
}
