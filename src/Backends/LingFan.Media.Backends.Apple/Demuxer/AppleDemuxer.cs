using System.Runtime.Versioning;
using System.Runtime.InteropServices;
using System.Runtime.ExceptionServices;
using LingFan.Media.Abstractions;
using LingFan.Media.Apple.Shared;

namespace LingFan.Media.Backends.Apple.Demuxer;

/// <summary>
/// 基于 Apple AVFoundation <c>AVAssetReader</c> passthrough 的 <see cref="IMediaDemuxer"/> 实现。
/// </summary>
/// <remarks>
/// <para><b>设计</b>：AVAssetReader 以 <c>outputSettings=nil</c> 直出<b>压缩</b> CMSampleBuffer（不解码），
/// 与契约要求的「demuxer -> decoder 分离」一致：本类只拆包，解码交给 <see cref="Decoders.AppleVideoDecoder"/> / <see cref="Decoders.AppleAudioDecoder"/>。</para>
/// <para><b>多轨交织</b>：为每个视频/音频轨建一个 <c>AVAssetReaderTrackOutput</c>，<see cref="ReadPacketAsync"/> 轮询各输出、
/// 按轨道索引打标返回；解码器据 <c>TrackIndex</c> 路由。轮询非严格 PTS 有序，但解码器侧有缓冲/重排，可接受。</para>
/// <para><b>关键帧判定</b>：<c>kCMSampleAttachmentKey_NotSync</c> 标记非同步帧（与 FFmpeg / Mozilla 判定一致）。</para>
/// <para><b>定位（Seek）</b>：AVAssetReader 不支持在读过程中改 timeRange，故 Seek 重建 Reader（保留 asset 与轨道句柄），
/// 经 <c>setTimeRange:</c> 设定 <c>[position, 无穷)</c> 后重新 startReading。</para>
/// <para><b>生命周期</b>：所有原生操作按登记顺序串行执行；关闭先拒绝新操作并取消当前读取，
/// 同步释放在有界等待内完成，异步释放真正异步等待。取消后未交付的包由实现负责释放。</para>
/// <para><b>重复打开</b>：先关闭并等待上一会话的全部原生资源释放，再连接新媒体流。</para>
/// <para><b>仅 Apple 可用</b>：非 Apple 运行时 OpenAsync 抛 <see cref="PlatformNotSupportedException"/>。</para>
/// <para><b>地址限制</b>：AVAssetReader 仅支持按地址（文件/URL）打开；内存/透传流（<see cref="IMediaStream.Location"/> 为 null）
/// 抛 <see cref="PlatformNotSupportedException"/>（失败即抛，不静默降级）。</para>
/// <para><b>分部划分</b>：Open 分部管资产打开、轨道枚举与 Reader 绑定。本文件为契约入口、读包与生命周期。</para>
/// </remarks>
[UnconditionalSuppressMessage("Trimming", "IL2050",
    Justification = "无 [ComImport]，使用原始 [LibraryImport] P/Invoke，不会被裁剪器移除。仅 Apple 运行时使用。")]
internal sealed partial class AppleDemuxer : IMediaDemuxer
{
    private readonly AppleBackend _backend;
    private readonly ILogger<AppleDemuxer> _logger;
    private readonly NativeOperationCoordinator _lifecycle;
    private static readonly TimeSpan CloseWaitTimeout = TimeSpan.FromSeconds(5);

    private IMediaStream? _stream;
    private nint _asset;            // AVURLAsset（+1 自有）
    private nint _tracksArray;      // [asset tracks]（CFRetain）
    private List<SourceTrack>? _sourceTracks;
    private nint _reader;           // AVAssetReader（+1 自有）
    private List<AppleTrackOutput>? _outputs;
    private int _nextOutput;

    private bool _opened;
    private bool _disposed;

    private IReadOnlyList<MediaTrack> _tracks = Array.Empty<MediaTrack>();
    private MediaMetadata _metadata = new();

    private sealed class SourceTrack
    {
        public int Index;
        public nint Track = nint.Zero;   // CFRetain
        public TrackType Type;
        public VideoCodec? VideoCodec;
        public AudioCodec? AudioCodec;
        public byte[] Extra = Array.Empty<byte>();
    }

    private sealed class AppleTrackOutput
    {
        public int Index;
        public nint Output = nint.Zero; // AVAssetReaderTrackOutput（+1 自有）
        public bool Eof;
    }

    /// <summary>初始化 Apple 解封装器的新实例。</summary>
    public AppleDemuxer(AppleBackend backend, ILogger<AppleDemuxer> logger)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _lifecycle = new NativeOperationCoordinator(CancelActiveReader, ReleaseSessionResources,
            ex => _logger.LogError(ex, "[APPLE-DEMUX] 取消 AVAssetReader 读取失败，继续等待安全释放。"));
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
        Task previousClose = _lifecycle.RequestClose();
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsIOS() && !OperatingSystem.IsMacCatalyst())
            throw new PlatformNotSupportedException(
                "Apple 解封装器仅支持 Apple 运行时（macOS / iOS / Mac Catalyst）。请使用 FFmpeg 作为跨平台后端。");

        string? location = stream.Location;
        if (string.IsNullOrEmpty(location))
            throw new PlatformNotSupportedException(
                "Apple 解封装器（AVAssetReader）仅支持按地址打开（文件路径或 http(s) URL），不支持内存/透传流。");

        ct.ThrowIfCancellationRequested();
        await stream.ConnectAsync(ct).ConfigureAwait(false);

        try
        {
            _stream = stream;
            await _lifecycle.RunReopenedAsync(previousClose, _ =>
            {
                OpenCore(location!);
                return true;
            }, ct).ConfigureAwait(false);
            _opened = true;
        }
        catch (Exception openError)
        {
            // 清理失败单独记录，不能覆盖真实的打开失败。
            try
            {
                await _lifecycle.CloseAsync().ConfigureAwait(false);
            }
            catch (Exception closeError)
            {
                _logger.LogError(closeError, "[APPLE-DEMUX] 打开失败后的原生资源清理失败");
            }
            ExceptionDispatchInfo.Capture(openError).Throw();
            throw;
        }

        _logger.LogInformation("[APPLE-DEMUX] 打开成功: {Count} 条轨道, 时长 {Duration}",
            _tracks.Count, _metadata.Duration);
    }

    /// <inheritdoc/>
    public async ValueTask<MediaPacket?> ReadPacketAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_opened || _outputs is null)
            throw new InvalidOperationException("解封装器未打开，请先调用 OpenAsync。");
        ct.ThrowIfCancellationRequested();

        return await _lifecycle.RunAsync(ReadPacketCore, ct, static packet => packet?.Dispose()).ConfigureAwait(false);
    }

    private MediaPacket? ReadPacketCore(CancellationToken ct)
    {
        var outputs = _outputs!;
        if (outputs.Count == 0) return null;
        if (outputs.TrueForAll(o => o.Eof)) return null;

        int start = _nextOutput % outputs.Count;
        for (int k = 0; k < outputs.Count; k++)
        {
            int idx = (start + k) % outputs.Count;
            var o = outputs[idx];
            if (o.Eof) continue;

            nint sbuf = AppleAvFoundation.CopyNextSampleBuffer(o.Output);
            if (sbuf == nint.Zero)
            {
                // nil 不总是流末：reader 失败（文件损坏/网络断）也返回 nil，必须区分，
                // 否则读取失败被误报为自然播完。
                ct.ThrowIfCancellationRequested();
                if (AppleAvFoundation.AssetReaderStatus(_reader) == AppleRuntime.AVAssetReaderStatusFailed)
                    throw new InvalidOperationException("[APPLE-DEMUX] AVAssetReader 读取失败（资产损坏或 I/O 错误）。");
                o.Eof = true;
                continue;
            }

            try
            {
                // 标记/空样本（无数据 buffer）-> 跳过，不产出空包
                nint dataBuffer = AppleRuntime.CMSampleBufferGetDataBuffer(sbuf);
                if (dataBuffer == nint.Zero) continue;

                int gpSt = AppleRuntime.CMBlockBufferGetDataPointer(
                    dataBuffer, 0, out nuint lengthAtOffset, out nuint totalLength, out nint dataPtr);
                if (gpSt != AppleRuntime.noErr || dataPtr == nint.Zero || totalLength == 0) continue;

                var data = new byte[(int)totalLength];
                if (lengthAtOffset >= totalLength)
                {
                    // 连续块：指针处可访问全部数据，直接拷贝
                    Marshal.Copy(dataPtr, data, 0, (int)totalLength);
                }
                else
                {
                    // 非连续块（子块引用拼接）：指针处只有 lengthAtOffset 字节可访问，
                    // 按 totalLength 直拷会越界读原生堆；必须经 CopyDataBytes 拷出连续副本。
                    unsafe
                    {
                        fixed (byte* pDst = data)
                        {
                            int cpSt = AppleRuntime.CMBlockBufferCopyDataBytes(
                                dataBuffer, 0, totalLength, (nint)pDst);
                            if (cpSt != AppleRuntime.noErr) continue;
                        }
                    }
                }

                double pts = AppleRuntime.CMSampleBufferGetPresentationTimeStamp(sbuf).ToSeconds();
                double dur = AppleRuntime.CMSampleBufferGetDuration(sbuf).ToSeconds();
                bool notSync = AppleAvFoundation.IsNotSyncSample(sbuf);

                _nextOutput = (idx + 1) % outputs.Count;
                return new MediaPacket(
                    o.Index, data, TimeSpan.FromSeconds(pts), TimeSpan.FromSeconds(dur), !notSync);
            }
            finally
            {
                // copyNextSampleBuffer 返回 +1（Create 规则），此处平衡
                AppleRuntime.CFRelease(sbuf);
            }
        }

        return null; // 全部 EOF
    }

    /// <inheritdoc/>
    public async Task<bool> SeekAsync(TimeSpan position, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_opened || _sourceTracks is null) return false;
        ct.ThrowIfCancellationRequested();

        return await _lifecycle.RunAsync(_ =>
        {
            try
            {
                CreateReader(position);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[APPLE-DEMUX] Seek 到 {Position} 失败", position);
                CloseReaderOnly();
                return false;
            }
        }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public void Close()
    {
        if (!_lifecycle.WaitForClose(CloseWaitTimeout))
            _logger.LogError("[APPLE-DEMUX] 原生读取未在有界时间内退出；已取消读取并延迟资源释放。");
    }

    private void CancelActiveReader()
    {
        // reader 与输出只在读取任务退出后释放，取消时两者仍有效。
        nint reader = Volatile.Read(ref _reader);
        if (reader != nint.Zero)
            AppleAvFoundation.AssetReaderCancelReading(reader);
    }

    private void ReleaseSessionResources()
    {
        _opened = false;
        CloseReaderOnly();

        if (_sourceTracks is not null)
        {
            foreach (var st in _sourceTracks)
                if (st.Track != nint.Zero) AppleRuntime.CFRelease(st.Track);
            _sourceTracks = null;
        }

        if (_tracksArray != nint.Zero)
        {
            AppleRuntime.CFRelease(_tracksArray);
            _tracksArray = nint.Zero;
        }
        if (_asset != nint.Zero)
        {
            AppleRuntime.CFRelease(_asset);
            _asset = nint.Zero;
        }
        _stream = null;
    }

    private void CloseReaderOnly()
    {
        // reader 与其输出都仍在有效期内；先解除输出引用，再释放 reader。
        // 取消只由生命周期协调器发起一次，不能在输出已释放后再次调用 cancelReading。
        if (_outputs is not null)
        {
            foreach (var o in _outputs)
                if (o.Output != nint.Zero) AppleRuntime.CFRelease(o.Output);
            _outputs = null;
        }
        if (_reader != nint.Zero)
        {
            AppleRuntime.CFRelease(_reader);
            _reader = nint.Zero;
        }
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        return new ValueTask(WaitForDisposeAsync());
    }

    private async Task WaitForDisposeAsync()
    {
        if (!await _lifecycle.WaitForCloseAsync(CloseWaitTimeout).ConfigureAwait(false))
            _logger.LogError("[APPLE-DEMUX] 原生读取未在有界时间内退出；已取消读取并延迟资源释放。");
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Close();
    }
}
