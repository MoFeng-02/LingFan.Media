using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace LingFan.Media.Backends.VLCNative.Demuxer;

/// <summary>
/// 基于自写 Apache-2.0 P/Invoke 的 <see cref="IMediaDemuxer"/> 实现。
/// </summary>
/// <remarks>
/// <para><b>VLC 架构适配</b>：VLC 内部一体化处理解封装+解码，不暴露原始压缩包。
/// 本实现将 VLC 的回调式帧交付适配为拉取式 IMediaDemuxer 接口：
/// VLC 内部线程经回调把解码帧写入 Channel，<see cref="ReadPacketAsync"/> 从 Channel 读取。</para>
/// <para>因此产出的 <see cref="MediaPacket"/> 携带<b>已解码帧数据</b>（VLC 直通）；
/// VLCVideoDecoder/VLCAudioDecoder 为直通解码器（pass-through）。</para>
/// <para><b>回调 ABI 要点（与 libvlc 原生声明对齐）：</b></para>
/// <list type="bullet">
/// <item>A 音频 setup 的 <c>format</c> 原生是 <c>char*</c>（按值）-> 声明 <c>IntPtr</c>，<b>绝不触碰</b>；
/// 强制 <c>:amem-format=s16l</c> 使 S16N 假设恒成立。</item>
/// <item>B 视频 <c>pitches</c>/<c>lines</c> 原生是数组（每平面一项）-> 声明 <c>IntPtr</c>，自行 <c>Marshal</c> 读写。</item>
/// <item>C 视频 cleanup 的 <c>opaque</c> 原生是 <c>void*</c>（按值）-> 声明 <c>IntPtr</c>。</item>
/// </list>
/// <para><b>帧戳策略</b>：音频 play 回调形参 pts 是 libvlc 绝对时钟域(us)，弃用之，改按
/// 「累计样本数 / 采样率」合成流内相对 PTS（与视频共用 _ptsBaseTicks 基准）。</para>
/// <para>视频帧 PTS：VLC 内存回调不向回调传递帧 PTS、mediaPlayer.Time 在 unlock 取值失真，
/// 故以播放起始墙钟为锚、按真实投递时刻合成并对齐帧最小间距（CFR 抖动/突发下跟随主时钟，消除落后丢帧）。</para>
/// <para><b>AOT 兼容</b>：sealed 类；12 个回调委托存字段防 GC；句柄用 nint；无反射。</para>
/// </remarks>
internal sealed partial class VLCNativeDemuxer : IMediaDemuxer
{
    private readonly VLCNativeBackend _backend;
    private readonly ILogger<VLCNativeDemuxer> _logger;

    // VLC 资源（原生句柄）
    private nint _media;
    private nint _mediaPlayer;
    private VLCNativeMediaStreamInput? _mediaInput;
    private IMediaStream? _sourceStream; // 仅地址式打开时持有，Close 时关闭

    // 帧交付 Channel
    private Channel<MediaPacket> _videoChannel;
    private Channel<MediaPacket> _audioChannel;

    // 视频回调委托（存字段防 GC 回收）
    private readonly LibVlcTypes.VideoFormatCb _videoFormatCb;
    private readonly LibVlcTypes.VideoCleanupCb _videoCleanupCb;
    private readonly LibVlcTypes.VideoLockCb _videoLockCb;
    private readonly LibVlcTypes.VideoUnlockCb _videoUnlockCb;
    private readonly LibVlcTypes.VideoDisplayCb _videoDisplayCb;

    // 音频回调委托
    private readonly LibVlcTypes.AudioSetupCb _audioSetupCb;
    private readonly LibVlcTypes.AudioCleanupCb _audioCleanupCb;
    private readonly LibVlcTypes.AudioPlayCb _audioPlayCb;
    private readonly LibVlcTypes.AudioPauseCb _audioPauseCb;
    private readonly LibVlcTypes.AudioResumeCb _audioResumeCb;
    private readonly LibVlcTypes.AudioFlushCb _audioFlushCb;
    private readonly LibVlcTypes.AudioDrainCb _audioDrainCb;

    // 播放器事件回调（EndReached / EncounteredError）：存字段防 GC 回收，回调在 libvlc 内部线程触发。
    private readonly LibVlcTypes.EventCb _eventCb;

    // 视频缓冲区管理
    private IntPtr _videoBuffer = IntPtr.Zero;
    private int _videoWidth;
    private int _videoHeight;
    private int _videoPitch;
    private int _videoTrackIndex = -1;
    private long _videoFrameDurationTicks;
    // 视频 PTS 合成：以播放起始墙钟为锚、按真实投递时刻合成 PTS，
    // 并对齐帧最小间距，使 PTS 在抖动/突发下跟随主时钟、不因落后而丢帧，保留正确帧序与间距。
    private bool _videoPtsAnchorStarted;
    private long _videoPtsAnchorTimestamp;
    private long _lastVideoPtsTicks;

    // 音频格式
    private int _audioSampleRate;
    private int _audioChannels;
    private int _audioBytesPerSample = 2;        // S16N（每样本 2 字节）
    private SampleFormat _audioSampleFormat = SampleFormat.S16;
    private int _audioTrackIndex = -1;
    private long _audioSampleCounter;

    // 音频抖动缓冲（吸收 VLC amem 突发投递，防 WASAPI 渲染欠载）：
    // 生产者 OnAudioPlay 入队；专用释放线程经 WriteAsync 等待音频通道容量（真实背压），
    // 通道满时暂停转交、由抖动缓冲吸收突发；超过上限时丢弃最旧音频并计数告警（最后防线）。
    // 后端内作用域，不影响 MF/FFmpeg。
    private readonly ConcurrentQueue<MediaPacket> _audioJitter = new();
    private const int AudioJitterMaxPackets = 2000; // ~40s@44.1k 上限，防失控增长
    private const int AudioJitterOverflowLogIntervalMs = 1000;
    private long _audioJitterOverflowDrops;
    private long _audioJitterOverflowLastLogTimestamp;

    /// <summary>抖动缓冲溢出累计丢弃的音频包数。</summary>
    internal long AudioJitterOverflowDrops => Volatile.Read(ref _audioJitterOverflowDrops);

    // 同步 Close 等待音频释放线程排空的宽限上限：超时即放弃等待继续释放，
    // 避免 Close 被释放线程无限阻塞（同步边界兜底，正常排空远小于此值）。
    private const int AudioReleaseDrainTimeoutMs = 500;
    private CancellationTokenSource? _audioReleaseCts;
    private Task? _audioReleaseTask;
    private readonly object _audioReleaseLock = new();

    // 格式协商回调触发标志：作为「视频/音频轨确实存在」的权威信号，
    // 弥补播放前 tracks_get 漏列视频轨的缺陷（详见 BuildTracksAfterPlayback）。
    private bool _videoFormatReceived;
    private bool _audioSetupReceived;

    // 时间轴基准（音视频合成 PTS 共同起点）
    private long _ptsBaseTicks;

    // 状态
    private bool _opened;
    private bool _disposed;
    private IReadOnlyList<MediaTrack> _tracks = Array.Empty<MediaTrack>();
    private MediaMetadata _metadata = new();

    /// <summary>
    /// 初始化 <see cref="VLCNativeDemuxer"/> 的新实例。
    /// </summary>
    public VLCNativeDemuxer(VLCNativeBackend backend, ILogger<VLCNativeDemuxer> logger)
        : this(logger)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _opened = false;
    }

    /// <summary>
    /// 仅初始化托管帧通道、事件状态与回调委托，不接触原生引擎。
    /// </summary>
    /// <remarks>
    /// 供不加载 libvlc 的单元测试构造解封装器；打开标志置真以允许 <see cref="ReadPacketAsync"/> 访问通道。
    /// 该实例不持有任何原生句柄，<see cref="Close"/> 与 <see cref="Dispose"/> 对空句柄安全。
    /// </remarks>
    internal VLCNativeDemuxer(ILogger<VLCNativeDemuxer> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _backend = null!;
        _opened = true;

        // 视频与音频分走独立有界通道：视频通道 DropOldest 可丢帧；
        // 音频通道 Wait 背压，由释放线程等待容量，避免视频突发挤掉音频或音频被静默丢弃。
        _videoChannel = CreateVideoChannel();
        _audioChannel = CreateAudioChannel();

        _videoFormatCb = OnVideoFormat;
        _videoCleanupCb = OnVideoCleanup;
        _videoLockCb = OnVideoLock;
        _videoUnlockCb = OnVideoUnlock;
        _videoDisplayCb = OnVideoDisplay;
        _audioSetupCb = OnAudioSetup;
        _audioCleanupCb = OnAudioCleanup;
        _audioPlayCb = OnAudioPlay;
        _audioPauseCb = OnAudioPause;
        _audioResumeCb = OnAudioResume;
        _audioFlushCb = OnAudioFlush;
        _audioDrainCb = OnAudioDrain;
        _eventCb = OnMediaPlayerEvent;
    }

    internal static Channel<MediaPacket> CreateVideoChannel() =>
        Channel.CreateBounded<MediaPacket>(
            new BoundedChannelOptions(96)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false
            });

    // 音频通道满时写入方必须等待（真实背压），不得静默丢弃已解码 PCM；
    // 仅抖动缓冲达到上限时允许有界丢弃并计数告警。视频通道仍可丢。
    internal static Channel<MediaPacket> CreateAudioChannel() =>
        Channel.CreateBounded<MediaPacket>(
            new BoundedChannelOptions(256)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false
            });

    /// <inheritdoc/>
    public IReadOnlyList<MediaTrack> Tracks => _tracks;

    /// <inheritdoc/>
    public MediaMetadata Metadata => _metadata;

    /// <inheritdoc/>
    public Task InitializeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }
}
