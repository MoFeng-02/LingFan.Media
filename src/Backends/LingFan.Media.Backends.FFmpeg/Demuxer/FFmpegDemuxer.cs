using System.IO;
using System.Runtime.InteropServices;
using LingFan.Media.Backends.FFmpeg.Interop;
using LingFan.Media.Backends.FFmpeg.SafeHandles;

namespace LingFan.Media.Backends.FFmpeg.Demuxer;

/// <summary>
/// 基于 FFmpeg libavformat 的 <see cref="IMediaDemuxer"/> 实现。
/// </summary>
/// <remarks>
/// <para><b>异步策略</b>：</para>
/// <list type="bullet">
/// <item><c>OpenAsync</c> / <c>ReadPacketAsync</c> / <c>SeekAsync</c>：使用 <c>await Task.Run(...)</c>
/// 将同步 FFmpeg 调用卸载到线程池——FFmpeg C API 本质同步，<c>Task.Run</c> 仅将阻塞从调用线程移到线程池，
/// 是<b>伪异步</b>而非真异步。但这是 FFmpeg C API 的固有局限（无原生异步 I/O API），
/// 未来若 FFmpeg 提供异步读取接口应替换。网络建连部分由 <c>stream.ConnectAsync</c> 提供真异步。</item>
/// <item><c>InitializeAsync</c>：接口契约，返回 <c>Task.CompletedTask</c>（无 I/O）。</item>
/// <item>AVIO <c>ReadPacketCallback</c>：同步边界（C 函数指针），调用 <see cref="IMediaStream.Read(Span{byte})"/>；
/// 网络建连已由 <see cref="OpenAsync"/> 在 <c>Task.Run</c> 前经 <see cref="IMediaStream.ConnectAsync"/> 异步完成。</item>
/// <item><c>Close</c> / <c>Dispose</c> / <c>DisposeAsync</c>：同步原生释放。</item>
/// </list>
/// <para><b>线程安全</b>：单线程使用（BufferManager 读取线程），非线程安全。</para>
/// <para><b>AOT 兼容</b>：sealed 类，SafeHandle 管理原生资源，无反射。</para>
/// </remarks>
internal sealed partial class FFmpegDemuxer : IMediaDemuxer
{
    private readonly ILogger<FFmpegDemuxer> _logger;

    // 原生资源
    private SafeAVFormatContextHandle? _formatContextHandle;
    private IntPtr _avioBuffer = IntPtr.Zero;
    private IntPtr _avioContext = IntPtr.Zero;

    // AVIO 回调委托（必须保持引用防止 GC 回收）
    // 用 object 存储避免 unsafe 字段声明（委托类型含指针参数需要 unsafe 上下文）
    private readonly AVIOReadFunc _readDelegate;
    private readonly AVIOSeekFunc _seekDelegate;

    // 流引用（AVIO 回调使用）
    private IMediaStream? _stream;

    // 状态
    private bool _opened;
    private bool _disposed;
    private IReadOnlyList<MediaTrack> _tracks = Array.Empty<MediaTrack>();
    private MediaMetadata _metadata = new();

    // 重播归零诊断：SeekAsync 设 _logFirstPacketAfterSeek=true，
    // ReadPacketCore 在 seek 后首包打印其时间戳，用于确证「回到起点」seek 落点是否已回到 约等于0
    // （matroska/webm 在 EOF 后 AVSEEK_FLAG_BACKWARD 到 ts=0 可能回绕到末关键帧
    // -> 重播视频冻结较长时间）。一次性诊断，不影响控制流。
    private bool _logFirstPacketAfterSeek;
    private long _lastSeekTargetTs;

    /// <summary>AVIO 缓冲区大小（字节）。</summary>
    private const int AvioBufferSize = 32768;

    /// <summary>
    /// 初始化 <see cref="FFmpegDemuxer"/> 的新实例。
    /// </summary>
    /// <param name="stream">媒体数据流。</param>
    /// <param name="logger">日志器。</param>
    public unsafe FFmpegDemuxer(IMediaStream stream, ILogger<FFmpegDemuxer> logger)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _readDelegate = new AVIOReadFunc(ReadPacketCallback);
        _seekDelegate = new AVIOSeekFunc(SeekCallback);
    }

    /// <inheritdoc/>
    public IReadOnlyList<MediaTrack> Tracks => _tracks;

    /// <inheritdoc/>
    public MediaMetadata Metadata => _metadata;

    /// <inheritdoc/>
    /// <remarks>接口契约：无 I/O，返回 <see cref="Task.CompletedTask"/>。</remarks>
    public Task InitializeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// 混合：<c>await stream.ConnectAsync</c>（真异步 I/O）+ <c>await Task.Run(OpenCore)</c>（伪异步：avformat_open_input + avformat_find_stream_info 为同步 C 调用）。
    /// FFmpeg AVIO 回调内部调用的 <see cref="IMediaStream.Read(Span{byte})"/> 此时已连接，仅做逐块同步读取。
    /// </remarks>
    public async Task OpenAsync(IMediaStream stream, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ObjectDisposedException.ThrowIf(_disposed, this);

        ct.ThrowIfCancellationRequested();
        _stream = stream;

        // 异步预建连（网络流在此完成 DNS/TLS 握手，不硬阻塞；文件/透传流为无操作）
        await stream.ConnectAsync(ct).ConfigureAwait(false);

        // 伪异步：avformat_open_input + avformat_find_stream_info 为同步 C 调用，Task.Run 仅卸载到线程池。
        // 未来改进：FFmpeg 无原生异步 API，除非更换为异步 I/O 层（如 libavformat async protocol）。
        await Task.Run(() => OpenCore(stream, ct), ct).ConfigureAwait(false);
        _opened = true;
    }

}
