using Microsoft.Extensions.Logging;

namespace LingFan.Media.Core;

/// <summary>
/// 字幕处理组件。轻量级，非完整管线。
/// </summary>
/// <remarks>
/// <para>字幕频率低、无 GPU 资源、显示时机由 Start/End 时间戳决定，</para>
/// <para>无需帧队列和同步器。</para>
/// <para>从 SubtitlePacketQueue 读取字幕包 -> SubtitleDecoder 解码 -> 缓存 SubtitleFrame -></para>
/// <para>按 clock.Position 检查当前应显示的字幕 -> 触发 SubtitleReceived 事件。</para>
/// <para>SubtitleFrame 不实现 IDisposableFrame（仅含 string + TimeSpan，无原生资源）。</para>
/// <para>Start/Pause/Stop 与显示检查为同步；ClearAsync（两阶段清空）为真异步 Task；
/// DisposeAsync 为契约兼容，内部走同步清理路径。</para>
/// </remarks>
public sealed partial class SubtitleProcessor : IAsyncDisposable, IDisposable
{
    private readonly ISubtitleDecoder _decoder;
    private readonly SubtitlePacketQueue _packetQueue;
    private readonly IMediaClock _clock;
    private readonly ILogger<SubtitleProcessor> _logger;

    private CancellationTokenSource _cts = new();
    private Task? _processTask;
    private volatile bool _isRunning;
    private volatile bool _isPaused;
    private volatile bool _pauseAcknowledged;
    private TaskCompletionSource<bool>? _pauseAckTcs;

    /// <summary>
    /// 解码锁：确保 DecodeAsync 与 Reset 不会并发执行。
    /// SubtitleLoop 在解码+缓存期间持有锁，Clear/ClearAsync 在 Clear+Reset 前获取锁。
    /// 即使暂停确认超时（处理线程卡在长解码中），锁也能确保安全。
    /// </summary>
    private readonly SemaphoreSlim _decodeLock = new(1, 1);
    private volatile bool _pendingDecoderReset;
    private bool _disposed;
    // 在途处理循环计数：归零表示字幕处理线程已退出，释放路径才可安全释放解码器。
    private int _activeLoopCount;

    /// <summary>字幕处理循环是否已退出（无在途解码线程）。释放路径用它作为释放解码器的安全判据。</summary>
    internal bool IsQuiescent => System.Threading.Volatile.Read(ref _activeLoopCount) == 0;

    private readonly object _subtitleLock = new();
    private readonly List<SubtitleFrame> _cachedSubtitles = new();
    private SubtitleFrame? _currentSubtitle;

    /// <summary>
    /// 初始化 <see cref="SubtitleProcessor"/> 的新实例。
    /// </summary>
    public SubtitleProcessor(
        ISubtitleDecoder decoder,
        SubtitlePacketQueue packetQueue,
        IMediaClock clock,
        ILogger<SubtitleProcessor> logger)
    {
        _decoder = decoder;
        _packetQueue = packetQueue;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>是否运行。</summary>
    public bool IsRunning => _isRunning;

    /// <summary>内部处理任务（供 DisposeAsync join）。</summary>
    internal Task? ProcessTask => _processTask;

    /// <summary>字幕帧到达事件（null = 无活动字幕，UI 清除显示）。</summary>
    public event EventHandler<SubtitleFrame?>? SubtitleReceived;

    /// <summary>
    /// 开始字幕处理。
    /// </summary>
    public void Start()
    {
        if (_isRunning)
        {
            _isPaused = false;
            return;
        }

        _isRunning = true;
        _isPaused = false;

        if (_cts.IsCancellationRequested)
        {
            _cts = new CancellationTokenSource();
        }

        Interlocked.Increment(ref _activeLoopCount);
        try
        {
            _processTask = Task.Run(async () =>
            {
                try { await SubtitleLoop().ConfigureAwait(false); }
                finally { Interlocked.Decrement(ref _activeLoopCount); }
            });
        }
        catch
        {
            Interlocked.Decrement(ref _activeLoopCount);
            throw;
        }
    }

    /// <summary>
    /// 暂停处理。
    /// </summary>
    public void Pause()
    {
        _isPaused = true;
    }

    /// <summary>
    /// 停止处理。
    /// </summary>
    public void Stop()
    {
        _isRunning = false;
        _isPaused = false;
        _cts.Cancel();
    }

    /// <summary>
    /// 清空缓存的字幕帧（Seek 后调用）。同步版本，用于无法 await 的场景。
    /// 先暂停处理线程，等待确认或获取解码锁后清空和重置，最后恢复运行。
    /// </summary>
    /// <remarks>
    /// <para>两阶段安全保证：</para>
    /// <list type="number">
    /// <item>暂停确认（150ms 超时）：快速路径，处理线程空闲时立即确认</item>
    /// <item>解码锁（2s 超时）：慢速路径，处理线程卡在长解码中时等待解码完成</item>
    /// </list>
    /// <para>即使暂停确认超时，解码锁也能确保 Reset 不与 DecodeAsync 并发。</para>
    /// <para>字幕循环频率低（10Hz），超时设为 150ms 以覆盖 Task.Delay(100)。</para>
    /// <para>优先使用异步版本 <see cref="ClearAsync"/>（无 Thread.Sleep 阻塞）。</para>
    /// </remarks>
    public void Clear()
    {
        var shouldResume = _isRunning && !_isPaused;
        if (_isRunning)
        {
            _pauseAcknowledged = false;
            _isPaused = true;

            // 阶段1: 等待暂停确认（快速路径，150ms 超时）
            // 字幕循环频率低（Task.Delay(100)），需更长超时
            for (var i = 0; i < 150 && !_pauseAcknowledged; i++)
            {
                Thread.Sleep(1);
            }

            if (!_pauseAcknowledged)
            {
                _logger.LogWarning("字幕处理暂停确认超时（150ms），等待解码锁确保安全");
            }

            // 阶段2: 获取解码锁（慢速路径，确保无 DecodeAsync 在执行）
            if (_decodeLock.Wait(TimeSpan.FromSeconds(2)))
            {
                try
                {
                    lock (_subtitleLock)
                    {
                        _cachedSubtitles.Clear();
                        _currentSubtitle = null;
                    }
                    _decoder.Reset();
                }
                finally
                {
                    _decodeLock.Release();
                }
            }
            else
            {
                _logger.LogError("字幕处理解码锁获取超时（2s），标记延迟 Reset 防止竞态崩溃");
                lock (_subtitleLock)
                {
                    _cachedSubtitles.Clear();
                    _currentSubtitle = null;
                }
                _pendingDecoderReset = true;   // 锁超时未做 Reset，待处理线程下次进入锁时补做，确保解码器状态必然复位
            }
        }
        else
        {
            // 处理线程未运行，无需锁
            lock (_subtitleLock)
            {
                _cachedSubtitles.Clear();
                _currentSubtitle = null;
            }
            _decoder.Reset();
        }

        if (shouldResume)
        {
            _isPaused = false;
        }
    }
}
