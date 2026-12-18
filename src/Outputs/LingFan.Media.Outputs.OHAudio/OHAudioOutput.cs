namespace LingFan.Media.Outputs.OHAudio;

/// <summary>
/// OHAudio 音频输出（OpenHarmony / HarmonyOS，API 12+），平台扩展。
/// </summary>
/// <remarks>
/// <para><b>职责</b>：通过 OpenHarmony NDK OHAudio（<c>libohaudio.so</c>）的回调拉取模式播放交错 S16LE PCM。</para>
/// <para><b>数据模型</b>：渲染回调运行在音频服务回调线程，按设备要求的固定帧长从托管环形缓冲
/// （500ms 容量）拉取 PCM；<see cref="Submit"/> 在音频管线线程写入环形缓冲，缓冲满时阻塞等待
/// （2 秒超时）形成背压；回调侧数据不足时补零静音，不丢帧、不抛错。</para>
/// <para><b>异步策略</b>：全部成员同步原生边界；<see cref="InitializeAsync"/> 与
/// <see cref="DisposeAsync"/> 是接口契约方法，无真实 I/O，返回已完成的 Task/ValueTask（非伪异步）；
/// <see cref="BeginStreamingAsync"/> 等待起播预填充或超时兜底。</para>
/// <para><b>音量</b>：软件增益（S16 样本缩放，写入环形缓冲前应用），与 AAudio / Apple AudioUnit 一致。</para>
/// <para><b>播放位置</b>：首帧媒体 PTS 锚点 + 经设备时间戳外推的真实 PCM 帧数换算时长。</para>
/// <para><b>AOT 兼容</b>：sealed 类；原生函数走 <see cref="LibraryImportAttribute"/>；回调为
/// <see cref="UnmanagedCallersOnlyAttribute"/> 静态方法 + <see cref="GCHandle"/> 用户数据，零反射。</para>
/// <para><b>平台边界</b>：仅 OpenHarmony 有效；平台门控在 <see cref="InitializeAsync"/>，非 OHOS 抛
/// <see cref="PlatformNotSupportedException"/>。编译期跨平台可编译。</para>
/// <para><b>分部划分</b>：Init 管初始化与渲染器创建；Ring 管数据通路；Clock 管播放游标与延迟；
/// Preroll 管起播预填充；Interop 管常量与原生声明。</para>
/// </remarks>
internal sealed unsafe partial class OHAudioOutput : IAudioOutput
{
    /// <summary>环形缓冲容量（毫秒）。</summary>
    private const int RingBufferMs = 500;
    /// <summary>Submit 背压等待超时（毫秒）。</summary>
    private const int SubmitTimeoutMs = 2000;
    /// <summary>设备延迟合理上限（毫秒）：超出按不可用处理（按 0 计）。</summary>
    private const int MaxDeviceLatencyMs = 5000;

    private readonly ILogger<OHAudioOutput> _logger;
    private readonly object _gate = new();

    private IntPtr _renderer;
    private GCHandle _selfHandle;
    private bool _readyForInit; // InitializeAsync 已完成
    private bool _initialized;
    private volatile bool _disposed;
    private int _sampleRate;
    private int _channels;
    private int _bytesPerFrame;
    private float _volume = 1.0f;

    /// <summary>初始化 <see cref="OHAudioOutput"/> 的新实例。</summary>
    /// <param name="logger">日志器。</param>
    public OHAudioOutput(ILogger<OHAudioOutput> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc/>
    public void Pause()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_initialized || _renderer == IntPtr.Zero) return;
        _ = OH_AudioRenderer_Pause(_renderer);
    }

    /// <inheritdoc/>
    public void Resume()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_initialized || _renderer == IntPtr.Zero) return;
        _ = OH_AudioRenderer_Start(_renderer);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// 清空托管环形缓冲并复位播放游标（同步、纯内存）。设备缓冲中已提交的残留由设备自然放完，
    /// 不调用原生 Flush（其状态前置条件依设备状态而异，避免在播放态触发非法状态）。
    /// </remarks>
    public void Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_initialized) return;
        lock (_gate)
        {
            _readPos = _writePos = _count = 0;
            Monitor.PulseAll(_gate);
        }
        ResetClockAccounting();
    }

    /// <inheritdoc/>
    public float Volume
    {
        get => _volume;
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _volume = Math.Clamp(value, 0.0f, 1.0f);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;

        lock (_gate)
        {
            _disposed = true;
            Monitor.PulseAll(_gate); // 唤醒阻塞中的 Submit（其检测 _disposed 后抛 ObjectDisposedException）
        }

        LogSummary();
        // 先停止并释放渲染器（释放后不再有回调），再释放 GCHandle
        ReleaseRenderer();
        if (_selfHandle.IsAllocated)
            _selfHandle.Free();

        _initialized = false;
        _readyForInit = false;
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask; // 契约方法：无 I/O 可 await，非伪异步
    }

    private void ReleaseRenderer()
    {
        IntPtr renderer = _renderer;
        if (renderer == IntPtr.Zero) return;
        _renderer = IntPtr.Zero;
        try
        {
            _ = OH_AudioRenderer_Stop(renderer);
            _ = OH_AudioRenderer_Release(renderer);
        }
        catch { /* 忽略释放错误 */ }
    }

    private void LogSummary()
    {
        if (_renderer == IntPtr.Zero) return;
        uint underflowCount = 0;
        try
        {
            _ = OH_AudioRenderer_GetUnderflowCount(_renderer, out underflowCount);
        }
        catch (EntryPointNotFoundException) { }
        int pendingBytes;
        lock (_gate) pendingBytes = _count;
        _logger.LogInformation(
            "[OHAUDIO] 汇总：回调={Callbacks} 拉取帧={FramesRendered} 补零帧={SilenceFrames} 环内残留字节={PendingBytes} 原生欠载={Underflow} 回调异常={Faults}",
            Interlocked.Read(ref _callbackCount), Interlocked.Read(ref _framesRendered),
            Interlocked.Read(ref _silenceFrames), pendingBytes, underflowCount,
            Interlocked.Read(ref _callbackFaults));
    }
}
