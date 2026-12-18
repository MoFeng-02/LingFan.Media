using LingFan.Media.Backends.OpenHarmony.Interop;

namespace LingFan.Media.Backends.OpenHarmony.Demuxer;

/// <summary>
/// 基于 OH_AVSource + OH_AVDemuxer 的 <see cref="IMediaDemuxer"/> 实现。
/// </summary>
/// <remarks>
/// <para><b>数据源</b>：统一经 <see cref="OpenHarmonyManagedDataSource"/> 桥接受管流
/// （OH_AVSource_CreateWithDataSourceExt），文件/网络/内存流同一路径；
/// 网络源复用 Sources 的 SSRF 策略，不把地址交给原生网络栈。</para>
/// <para><b>多轨交织</b>：OpenHarmony 解封装器按轨道读样（无自动交错），本实现维护各已选轨道的
/// 单包预读缓冲，每次取 PTS 最小的队头包，保证 <see cref="ReadPacketAsync"/> 输出按 PTS 递增交错，
/// 调用方按 <see cref="MediaPacket.TrackIndex"/> 路由。</para>
/// <para><b>异步策略</b>：OpenAsync/ReadPacketAsync/SeekAsync 经 Task.Run 卸载同步原生调用
/// （原生 C API 本质同步）；建连在 Task.Run 前经 ConnectAsync 异步完成。</para>
/// <para><b>仅 OpenHarmony 可用</b>：非 OHOS 运行时 OpenAsync 抛 <see cref="PlatformNotSupportedException"/>。</para>
/// <para><b>fail-closed</b>：源创建失败/轨道解析失败显式抛异常，由回退中间件交其他后端。</para>
/// </remarks>
internal sealed partial class OpenHarmonyDemuxer : IMediaDemuxer
{
    private readonly OpenHarmonyBackend _backend;
    private readonly ILogger<OpenHarmonyDemuxer> _logger;

    private IMediaStream? _stream;
    private OpenHarmonyManagedDataSource? _dataSource;
    private nint _source;
    private nint _demuxer;

    // 各已选轨道的读样缓冲（原生 OH_AVBuffer，容量按轨道 max-input-size 定，不足时增长重建）。
    private readonly List<TrackReader> _readers = new();
    // 单包预读缓冲（按 PTS 交错用）：索引与 _readers 对齐，null = 该轨道暂无预读包。
    private MediaPacket?[] _pending = Array.Empty<MediaPacket?>();
    private bool[] _trackEos = Array.Empty<bool>();

    private bool _opened;
    private bool _disposed;

    private IReadOnlyList<MediaTrack> _tracks = Array.Empty<MediaTrack>();
    private MediaMetadata _metadata = new();

    /// <summary>初始化 OpenHarmony 解封装器的新实例。</summary>
    /// <param name="backend">后端入口。</param>
    /// <param name="logger">日志器。</param>
    public OpenHarmonyDemuxer(OpenHarmonyBackend backend, ILogger<OpenHarmonyDemuxer> logger)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc/>
    public IReadOnlyList<MediaTrack> Tracks => _tracks;

    /// <inheritdoc/>
    public MediaMetadata Metadata => _metadata;

    /// <inheritdoc/>
    public Task InitializeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.CompletedTask; // 接口契约：无 I/O
    }

    /// <inheritdoc/>
    public async Task OpenAsync(IMediaStream stream, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_opened)
            throw new InvalidOperationException("OpenHarmonyDemuxer 实例已打开，不可重复打开；请新建实例。");

        OpenHarmonyRuntime.EnsureOpenHarmony();

        // 建连前置到异步路径：readAt 是同步 C 回调，无法 await 建连。
        await stream.ConnectAsync(ct).ConfigureAwait(false);
        if (stream.Length <= 0)
            throw new NotSupportedException("OpenHarmony 解封装器要求已知且非零的流长度（OH_AVDataSource.size 契约）。");

        _stream = stream;
        // 原生创建与轨道解析是同步 C 调用，卸载到线程池。
        await Task.Run(() => OpenCore(stream, ct), ct).ConfigureAwait(false);
        _opened = true;
    }

    private void OpenCore(IMediaStream stream, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        _dataSource = new OpenHarmonyManagedDataSource(stream);
        _source = OhosAvSource.OH_AVSource_CreateWithDataSourceExt(_dataSource.StructPtr, _dataSource.UserData);
        if (_source == nint.Zero)
            throw new NotSupportedException("OH_AVSource 创建失败（容器不受支持或数据不可读）。");

        _demuxer = OhosAvDemuxer.OH_AVDemuxer_CreateWithSource(_source);
        if (_demuxer == nint.Zero)
            throw new NotSupportedException("OH_AVDemuxer 创建失败。");

        (_tracks, _metadata) = ParseTracksAndMetadata(_source);
        ct.ThrowIfCancellationRequested();

        // 选中全部音视频轨道并建读样缓冲；字幕轨道当前后端不消费，不选中。
        foreach (var track in _tracks)
        {
            if (track.Type == TrackType.Subtitle) continue;
            var err = OhosAvDemuxer.OH_AVDemuxer_SelectTrackByID(_demuxer, (uint)track.Index);
            if (err != OhosAvErrCode.Ok)
                throw new NotSupportedException($"OH_AVDemuxer 选中轨道 {track.Index} 失败：{err}。");
            _readers.Add(new TrackReader(track.Index, InitialSampleCapacity(track)));
        }
        _pending = new MediaPacket?[_readers.Count];
        _trackEos = new bool[_readers.Count];

        _logger.LogInformation("[OHOS-DEMUX] 打开成功：轨道={Tracks} 时长={Duration} 容器={Container}",
            _tracks.Count, _metadata.Duration, _metadata.ContainerFormat);
    }

    /// <inheritdoc/>
    public ValueTask<MediaPacket?> ReadPacketAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_opened)
            return new ValueTask<MediaPacket?>((MediaPacket?)null);
        ct.ThrowIfCancellationRequested();
        // 原生读样是同步 C 调用且可能阻塞 I/O，卸载到线程池（真异步边界）。
        return new ValueTask<MediaPacket?>(Task.Run(ReadPacketCore, ct));
    }

    /// <inheritdoc/>
    public Task<bool> SeekAsync(TimeSpan position, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_opened) return Task.FromResult(false);
        return Task.Run(() => SeekCore(position), ct);
    }

    private bool SeekCore(TimeSpan position)
    {
        long ms = (long)Math.Max(0, position.TotalMilliseconds);
        // PreviousSync：落点不晚于目标，管线自行丢弃目标时间之前的帧（与契约「非精确落点」一致）。
        var err = OhosAvDemuxer.OH_AVDemuxer_SeekToTime(_demuxer, ms, OhosAvSeekMode.PreviousSync);
        if (err != OhosAvErrCode.Ok)
        {
            _logger.LogWarning("[OHOS-DEMUX] 定位失败：{Err}（目标 {Ms}ms）", err, ms);
            return false;
        }

        // 丢弃预读包与 EOF 标记：定位后各轨道从新位置重新读样。
        for (int i = 0; i < _pending.Length; i++)
        {
            _pending[i]?.Dispose();
            _pending[i] = null;
            _trackEos[i] = false;
        }
        return true;
    }

    /// <inheritdoc/>
    public void Close()
    {
        // 释放原生资源但保留实例可查询状态；流由 Dispose 释放。
        ReleaseNative();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisposeCore();
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        DisposeCore();
        return ValueTask.CompletedTask;
    }

    private void DisposeCore()
    {
        ReleaseNative();
        _stream?.Close();
        _stream = null;
    }

    private void ReleaseNative()
    {
        for (int i = 0; i < _pending.Length; i++)
        {
            _pending[i]?.Dispose();
            _pending[i] = null;
        }
        foreach (var reader in _readers) reader.Dispose();
        _readers.Clear();

        if (_demuxer != nint.Zero)
        {
            OhosAvDemuxer.OH_AVDemuxer_Destroy(_demuxer);
            _demuxer = nint.Zero;
        }
        if (_source != nint.Zero)
        {
            OhosAvSource.OH_AVSource_Destroy(_source);
            _source = nint.Zero;
        }
        // 数据源结构须活到 source 销毁之后（NDK 生命周期契约）。
        _dataSource?.Dispose();
        _dataSource = null;
    }

    /// <summary>轨道读样缓冲：原生 OH_AVBuffer + 容量增长。</summary>
    private sealed class TrackReader : IDisposable
    {
        public int TrackIndex { get; }
        public nint Buffer { get; private set; }
        public int Capacity { get; private set; }

        public TrackReader(int trackIndex, int capacity)
        {
            TrackIndex = trackIndex;
            Capacity = capacity;
            Buffer = OhosMediaCore.OH_AVBuffer_Create(capacity);
            if (Buffer == nint.Zero)
                throw new NotSupportedException($"OH_AVBuffer 创建失败（容量 {capacity}）。");
        }

        /// <summary>容量不足时增长重建（旧缓冲销毁）。</summary>
        /// <param name="required">所需最小容量。</param>
        public void Grow(int required)
        {
            int next = Math.Max(required, Capacity * 2);
            var newBuf = OhosMediaCore.OH_AVBuffer_Create(next);
            if (newBuf == nint.Zero)
                throw new NotSupportedException($"OH_AVBuffer 增长失败（容量 {next}）。");
            OhosMediaCore.OH_AVBuffer_Destroy(Buffer);
            Buffer = newBuf;
            Capacity = next;
        }

        public void Dispose()
        {
            if (Buffer != nint.Zero)
            {
                OhosMediaCore.OH_AVBuffer_Destroy(Buffer);
                Buffer = nint.Zero;
            }
        }
    }
}