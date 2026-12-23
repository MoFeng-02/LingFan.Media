using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Core;

/// <summary>
/// 缓冲管理器实现。管理 Demuxer 到 Decoder 之间的数据包缓冲，
/// 监控缓冲状态，触发 Buffering/Ready 状态转换。
/// </summary>
/// <remarks>
/// <para>线程安全：预读取循环与调用方（状态查询/定位操作）并发访问，使用 <see cref="System.Threading.Channels.Channel{T}"/>；
/// 缓冲状态判定（Buffering/Ready 转换）在预读取循环内完成，无独立监控线程。</para>
/// <para>FrameBuffer 无 SubtitleFrameQueue——字幕帧仅含文本和时间戳，</para>
/// <para>无 GPU 资源、无需 Dispose。字幕帧由 SubtitleProcessor 内部缓存管理。</para>
/// </remarks>
public sealed partial class BufferManager : IBufferManager
{
    private readonly IMediaDemuxer _demuxer;
    private readonly ILogger<BufferManager> _logger;
    private Channel<MediaPacket> _videoPacketQueue;
    private Channel<MediaPacket> _audioPacketQueue;
    private readonly SubtitlePacketQueue _subtitlePacketQueue;

    private readonly object _stateLock = new();
    private BufferState _state = BufferState.Empty;
    private TimeSpan _bufferedDuration = TimeSpan.Zero;
    private long _bufferedBytes;
    private bool _isReady;
    private TimeSpan _targetDuration = TimeSpan.FromSeconds(5);
    private TimeSpan _readyThreshold = TimeSpan.FromSeconds(2);
    private TimeSpan _starvedThreshold = TimeSpan.Zero; // 本地文件无 Starved
    private CancellationTokenSource _cts = new();
    private Task? _readerTask;
    private int _videoTrackIndex = -1;
    private int _audioTrackIndex = -1;

    // 包通道是否已被关闭（流末或读取故障）。重建与否据此显式判断，不再依赖上一轮残留状态推断。
    private bool _channelsClosed;

    // 下一次 StartAsync 是否需要重建包通道：由 PrepareForSeek 在定位前按通道关闭状态显式设定。
    private bool _rebuildChannelsOnStart;

    // 定位进行中：直到读到定位后的首个包为止。用于区分「定位后读链路断裂」与「正常流末」。
    private bool _seekPending;

    /// <summary>
    /// 初始化 <see cref="BufferManager"/> 的新实例。
    /// </summary>
    /// <param name="demuxer">解封装器。</param>
    /// <param name="logger">日志器。</param>
    public BufferManager(IMediaDemuxer demuxer, ILogger<BufferManager> logger)
    {
        _demuxer = demuxer;
        _logger = logger;

        // 统计记账收敛在包通道内：写入成功才计入、取走即扣减，保证统计等于「当前在队量」。
        _videoPacketQueue = new StatTrackedPacketChannel(CreateVideoChannel(), AdjustBufferStats);
        _audioPacketQueue = new StatTrackedPacketChannel(CreateAudioChannel(), AdjustBufferStats);
        _subtitlePacketQueue = new SubtitlePacketQueue(AdjustBufferStats);
    }

    /// <summary>缓冲统计增量入口：包通道写入成功传正增量、取走传负增量（字节, 时长）。</summary>
    private void AdjustBufferStats(long bytes, TimeSpan duration)
    {
        lock (_stateLock)
        {
            _bufferedBytes += bytes;
            _bufferedDuration += duration;
        }
    }

    // 队列容量须能容纳「整段媒体」的包（硬件解码器输出缓冲池建立存在显著延迟，
    // 期间视频解码器 0 帧产出、DecodeLoop 暂停消费；若队列容量太小，demuxer 会因 WriteAsync
    // 阻塞而停止读包 -> 视频包断供 -> 解码器无输入 -> 永久 0 帧。大容量让 demuxer 持续读完整文件，
    // 视频解码器恢复输出时随要随有。内存：视频 1024x均值帧大小（~30MB 上限）、音频 4096x~0.4KB）。
    private static Channel<MediaPacket> CreateVideoChannel()
        => Channel.CreateBounded<MediaPacket>(new BoundedChannelOptions(1024)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = true
        });

    private static Channel<MediaPacket> CreateAudioChannel()
        => Channel.CreateBounded<MediaPacket>(new BoundedChannelOptions(4096)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = true
        });

    /// <inheritdoc />
    public TimeSpan BufferedDuration
    {
        get { lock (_stateLock) return _bufferedDuration; }
    }

    /// <inheritdoc />
    public long BufferedBytes
    {
        get { lock (_stateLock) return _bufferedBytes; }
    }

    /// <inheritdoc />
    public bool IsReady
    {
        get { lock (_stateLock) return _isReady; }
    }

    /// <inheritdoc />
    public BufferState State
    {
        get { lock (_stateLock) return _state; }
    }

    /// <inheritdoc />
    public TimeSpan TargetDuration
    {
        get { lock (_stateLock) return _targetDuration; }
        set
        {
            lock (_stateLock)
            {
                _targetDuration = value;
                // 自动调整 Ready 阈值为目标的 40%
                _readyThreshold = TimeSpan.FromTicks(value.Ticks * 40 / 100);
            }
        }
    }

    /// <inheritdoc />
    public event EventHandler<BufferProgressEventArgs>? BufferProgressChanged;

    /// <summary>
    /// 读取线程故障（非取消、非流结束的异常）。
    /// </summary>
    /// <remarks>
    /// 触发时包队列已被标记 Complete（消费管线以 EOF 收场，不会永久等待），
    /// 订阅方应将播放会话转入错误状态并对外报告。
    /// </remarks>
    public event EventHandler<Exception>? ReaderFaulted;

    /// <summary>视频数据包队列（供 VideoPipeline 消费）。</summary>
    public Channel<MediaPacket> VideoPacketQueue => _videoPacketQueue;

    /// <summary>音频数据包队列（供 AudioPipeline 消费）。</summary>
    public Channel<MediaPacket> AudioPacketQueue => _audioPacketQueue;

    /// <summary>字幕数据包队列（供 SubtitleProcessor 消费）。</summary>
    public SubtitlePacketQueue SubtitlePacketQueue => _subtitlePacketQueue;

    /// <summary>
    /// 设置轨道索引（由 MediaPlayer.OpenAsync 调用）。
    /// </summary>
    public void SetTrackIndices(int videoTrackIndex, int audioTrackIndex)
    {
        _videoTrackIndex = videoTrackIndex;
        _audioTrackIndex = audioTrackIndex;
    }

    /// <summary>
    /// 配置本地文件缓冲目标（就绪阈值按目标时长的 2/5 推算）。
    /// </summary>
    /// <param name="target">缓冲目标时长；null 用默认 5 秒，非正值忽略（保留当前值）。</param>
    public void ConfigureLocalBuffer(TimeSpan? target = null)
    {
        TimeSpan effective = target ?? TimeSpan.FromSeconds(5);
        if (effective <= TimeSpan.Zero) return;
        lock (_stateLock)
        {
            _targetDuration = effective;
            _readyThreshold = TimeSpan.FromTicks(effective.Ticks * 2 / 5);
        }
    }

    /// <summary>
    /// 配置为网络流模式（更大缓冲目标；就绪与饥饿阈值按目标时长的 1/6 与 1/30 推算）。
    /// </summary>
    /// <param name="target">缓冲目标时长；null 用默认 30 秒，非正值忽略（保留当前值）。</param>
    public void ConfigureForNetworkStream(TimeSpan? target = null)
    {
        TimeSpan effective = target ?? TimeSpan.FromSeconds(30);
        if (effective <= TimeSpan.Zero) return;
        lock (_stateLock)
        {
            _targetDuration = effective;
            _readyThreshold = TimeSpan.FromTicks(effective.Ticks / 6);
            _starvedThreshold = TimeSpan.FromTicks(effective.Ticks / 30);
        }
    }

    /// <inheritdoc />
    /// <summary>
    /// 定位前的显式状态准备：记录是否需要重建包通道，并进入「定位中」窗口。
    /// </summary>
    /// <remarks>
    /// 播放中定位时通道仍然可写，无需重建；只有流已结束（通道曾关闭）时才需要重建。
    /// 本方法必须在 <see cref="StartAsync"/> 之前调用，判断依据才会反映定位前的真实状态。
    /// </remarks>
    public void PrepareForSeek()
    {
        _seekPending = true;
        _rebuildChannelsOnStart = _channelsClosed;
    }

    /// <summary>
    /// 启动（或定位后重启）预读取循环：停止并等待旧读线程退出、重建 CTS、
    /// 按需重建包通道，进入 Buffering 状态并拉起后台读取循环。
    /// </summary>
    /// <param name="ct">启动阶段的取消令牌；只控制等待旧读取退出和缓冲 Ready，不绑定常驻读取循环。</param>
    /// <returns>缓冲 Ready、流结束或取消时完成的任务；读取循环本身继续在后台运行。</returns>
    /// <remarks>定位场景须先调用 <see cref="PrepareForSeek"/>，通道重建判断才反映定位前的真实状态。</remarks>
    public async Task StartAsync(CancellationToken ct = default)
    {
        // 停止旧的读取线程（Seek 场景）
        _cts.Cancel();
        if (_readerTask != null)
        {
            // 取消是预期退出；其余异常说明读线程已因真实 I/O 故障死亡——留痕供诊断，
            // 不在此抛出（启动编排继续，故障由 ReaderFaulted 事件链路上报）。
            try { await _readerTask.WaitAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _logger.LogWarning(ex, "旧读取线程非取消退出（Seek 重启前），故障详情见 ReaderFaulted 链路"); }
        }

        ct.ThrowIfCancellationRequested();

        // 后台读取只服从会话生命周期；Open/Seek 调用方的操作令牌不得在其返回后切断供包。
        _cts = new CancellationTokenSource();
        var internalToken = _cts.Token;

        // 定位前由 PrepareForSeek 显式设定：播放中定位时通道仍然可写，不需要重建；
        // 只有流已结束（通道曾关闭）时才重建，避免把仍在消费的管线连到已关闭的通道上。
        if (_rebuildChannelsOnStart)
        {
            _rebuildChannelsOnStart = false;
            ResetQueues();
            _channelsClosed = false;
        }

        lock (_stateLock)
        {
            _state = BufferState.Buffering;
            _isReady = false;
        }

        OnBufferProgressChanged();

        // 启动后台读取线程（持续填充包队列）
        // 完成源必须异步续传：同步续传会让 StartAsync 的 await 在读取循环的线程上内联恢复，
        // 故障分支里 TrySetException 之后的内联抛出会截断后续的故障上报，订阅方收不到通知。
        var readyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _readerTask = Task.Run(() => ReaderLoopAsync(internalToken, readyTcs));

        // 等待 Ready 或流结束；取消只中止本次启动等待，读取循环由会话 Stop 负责回收。
        try
        {
            await readyTcs.Task.WaitAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _cts.Cancel();
            throw;
        }
    }


}
