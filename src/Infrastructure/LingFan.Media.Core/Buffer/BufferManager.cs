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
public sealed class BufferManager : IBufferManager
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

        // 队列容量须能容纳「整段媒体」的包（硬件解码器输出缓冲池建立存在显著延迟，
        // 期间视频解码器 0 帧产出、DecodeLoop 暂停消费；若队列容量太小，demuxer 会因 WriteAsync
        // 阻塞而停止读包 -> 视频包断供 -> 解码器无输入 -> 永久 0 帧。大容量让 demuxer 持续读完整文件，
        // 视频解码器恢复输出时随要随有。内存：视频 1024x均值帧大小（~30MB 上限）、音频 4096x~0.4KB）。
        _videoPacketQueue = Channel.CreateBounded<MediaPacket>(
            new BoundedChannelOptions(1024)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = true
            });

        _audioPacketQueue = Channel.CreateBounded<MediaPacket>(
            new BoundedChannelOptions(4096)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = true
            });

        _subtitlePacketQueue = new SubtitlePacketQueue();
    }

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
    /// 配置为网络流模式（更大缓冲目标）。
    /// </summary>
    public void ConfigureForNetworkStream()
    {
        lock (_stateLock)
        {
            _targetDuration = TimeSpan.FromSeconds(30);
            _readyThreshold = TimeSpan.FromSeconds(5);
            _starvedThreshold = TimeSpan.FromSeconds(1);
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
    /// <param name="ct">外部取消令牌；与内部 CTS 链接后传入读取循环。</param>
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
            try { await _readerTask; }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _logger.LogWarning(ex, "旧读取线程非取消退出（Seek 重启前），故障详情见 ReaderFaulted 链路"); }
        }

        // 重建 CTS
        _cts = new CancellationTokenSource();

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
        var readyTcs = new TaskCompletionSource<bool>();
        _readerTask = Task.Run(() => ReaderLoopAsync(_cts.Token, ct, readyTcs));

        // 等待 Ready 或流结束或取消
        await readyTcs.Task;
    }

    private async Task ReaderLoopAsync(
        CancellationToken internalCt,
        CancellationToken externalCt,
        TaskCompletionSource<bool> readyTcs)
    {
        try
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(internalCt, externalCt);

            while (!linkedCts.Token.IsCancellationRequested)
            {
                var packet = await _demuxer.ReadPacketAsync(linkedCts.Token);
                if (packet == null)
                {
                    // 定位后未读到任何包即遇流末：落点可能超出可解码范围，或读链路已经断开。
                    // 照常关闭通道（否则读取线程悬挂、消费侧永久空转），但留下可定位的上下文，
                    // 避免把「定位后读链路断裂」静默伪装成「播放完毕」。
                    if (_seekPending)
                    {
                        _seekPending = false;
                        _logger.LogWarning("定位后未读到任何包即遇流末（落点可能超出可解码范围，或读链路已断开）");
                    }

                    // 流结束，标记队列完成
                    Complete();
                    lock (_stateLock)
                    {
                        _state = BufferState.Ready;
                        _isReady = true;
                    }
                    OnBufferProgressChanged();
                    readyTcs.TrySetResult(true);
                    return;
                }

                // 定位后已读到新包：定位窗口结束，后续流末按正常播放完毕处理。
                if (_seekPending)
                    _seekPending = false;

                // 更新缓冲统计（在分发前，避免 Dispose 后访问已释放对象属性）
                UpdateBufferStats(packet);

                // 按 TrackIndex 分发
                if (packet.TrackIndex == _videoTrackIndex)
                {
                    try { await _videoPacketQueue.Writer.WriteAsync(packet, linkedCts.Token); }
                    catch (OperationCanceledException) { packet.Dispose(); throw; }
                    catch (ChannelClosedException) { packet.Dispose(); throw; }
                }
                else if (packet.TrackIndex == _audioTrackIndex)
                {
                    try { await _audioPacketQueue.Writer.WriteAsync(packet, linkedCts.Token); }
                    catch (OperationCanceledException) { packet.Dispose(); throw; }
                    catch (ChannelClosedException) { packet.Dispose(); throw; }
                }
                else
                {
                    // 字幕或其他轨道
                    if (!_subtitlePacketQueue.TryEnqueue(packet))
                        packet.Dispose(); // 队列满，丢弃包防泄漏
                }

                // 检查是否达到 Ready 阈值（仅首次通知）
                if (CheckReady())
                {
                    readyTcs.TrySetResult(true);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 正常取消
            readyTcs.TrySetCanceled();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "缓冲管理器读取异常");
            // 读线程已死、不会再有数据：队列必须 Complete，否则消费管线在空通道上永久等待。
            // Complete 幂等（TryComplete），与正常流结束路径共用；错误本身经 ReaderFaulted 上报。
            Complete();
            readyTcs.TrySetException(ex);
            ReaderFaulted?.Invoke(this, ex);
        }
    }

    /// <inheritdoc />
    public void Stop()
    {
        _cts.Cancel();
    }

    /// <summary>内部读取任务（供 DisposeAsync join）。</summary>
    internal Task? ReaderTask => _readerTask;

    /// <inheritdoc />
    /// <remarks>
    /// 「归零统计 + 排空队列」必须在同一把 <c>_stateLock</c> 内完成：读取线程累加
    /// <c>_bufferedDuration</c>/<c>_bufferedBytes</c> 与判定就绪都在同一把锁内，
    /// 若在锁外逐包 Dispose，读线程可能把刚被清空的队列重新计入统计，统计与队列实际内容脱节。
    /// 排空本身不 await（<c>TryRead</c>），不会造成锁内等待；读线程的写入在锁外 await，不会死锁。
    /// </remarks>
    public void Clear()
    {
        lock (_stateLock)
        {
            _state = BufferState.Empty;
            _bufferedDuration = TimeSpan.Zero;
            _bufferedBytes = 0;
            _isReady = false;

            // 清空并 Dispose 所有包
            while (_videoPacketQueue.Reader.TryRead(out var packet))
                packet.Dispose();

            while (_audioPacketQueue.Reader.TryRead(out var packet))
                packet.Dispose();

            _subtitlePacketQueue.Clear();
        }

        OnBufferProgressChanged();
    }

    /// <summary>标记队列完成（流结束）。</summary>
    public void Complete()
    {
        _channelsClosed = true;
        _videoPacketQueue.Writer.TryComplete();
        _audioPacketQueue.Writer.TryComplete();
        _subtitlePacketQueue.Complete();
    }

    /// <summary>
    /// 重置所有包队列。用于 Seek after stream end 场景：
    /// 流结束后包队列已 Complete，重建通道以恢复可写状态。
    /// </summary>
    /// <remarks>
    /// <para>纯内存同步操作（无 I/O）。重建视频/音频有界通道，并重置字幕队列与缓冲状态统计。</para>
    /// <para>帧队列（FrameQueue/SampleQueue）不由本管理器持有，由 MediaPlayer 在 Seek 时
    /// 经管线 Flush 清空重置，故此处不处理。</para>
    /// </remarks>
    public void ResetQueues()
    {
        // 终止旧通道写入（幂等）
        _videoPacketQueue.Writer.TryComplete();
        _audioPacketQueue.Writer.TryComplete();

        // 排空并释放旧通道中残留的包（MediaPacket 可能持有原生 _dataOwner，
        // 不释放会泄漏原生引用计数；读取线程已停止，无并发写入，TryRead 非阻塞安全）
        while (_videoPacketQueue.Reader.TryRead(out var vPacket))
            vPacket.Dispose();
        while (_audioPacketQueue.Reader.TryRead(out var aPacket))
            aPacket.Dispose();

        // 重建有界通道（恢复可写，参数与原构造一致）
        // 队列容量须能容纳「整段媒体」的包（硬件解码器输出缓冲池建立存在显著延迟，
        // 期间视频解码器 0 帧产出、DecodeLoop 暂停消费；若队列容量太小，demuxer 会因 WriteAsync
        // 阻塞而停止读包 -> 视频包断供 -> 解码器无输入 -> 永久 0 帧。大容量让 demuxer 持续读完整文件，
        // 视频解码器恢复输出时随要随有。内存：视频 1024x均值帧大小（~30MB 上限）、音频 4096x~0.4KB）。
        _videoPacketQueue = Channel.CreateBounded<MediaPacket>(
            new BoundedChannelOptions(1024)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = true
            });

        _audioPacketQueue = Channel.CreateBounded<MediaPacket>(
            new BoundedChannelOptions(4096)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = true
            });

        // 字幕队列重置（重建通道）
        _subtitlePacketQueue.Reset();

        // 重置缓冲状态
        lock (_stateLock)
        {
            _state = BufferState.Empty;
            _bufferedDuration = TimeSpan.Zero;
            _bufferedBytes = 0;
            _isReady = false;
        }

        OnBufferProgressChanged();
    }

    private void UpdateBufferStats(MediaPacket packet)
    {
        lock (_stateLock)
        {
            _bufferedBytes += packet.Data.Length;
            if (packet.Duration > TimeSpan.Zero)
                _bufferedDuration += packet.Duration;
        }
    }

    private bool CheckReady()
    {
        lock (_stateLock)
        {
            if (_isReady)
                return false; // 已 Ready，不再重复通知

            // Ready 条件：缓冲时长达到阈值，或无时长信息但有字节（某些容器无 Duration）
            if (_bufferedDuration >= _readyThreshold
                || (_bufferedDuration == TimeSpan.Zero && _bufferedBytes > 0))
            {
                _state = BufferState.Ready;
                _isReady = true;
                OnBufferProgressChanged();
                return true;
            }

            return false;
        }
    }

    private void OnBufferProgressChanged()
    {
        BufferProgressEventArgs args;
        lock (_stateLock)
        {
            var progress = _targetDuration > TimeSpan.Zero
                ? Math.Min(1.0f, (float)(_bufferedDuration / _targetDuration))
                : 1.0f;

            args = new BufferProgressEventArgs(_state, _bufferedDuration, _bufferedBytes, progress);
        }

        BufferProgressChanged?.Invoke(this, args);
    }
}
