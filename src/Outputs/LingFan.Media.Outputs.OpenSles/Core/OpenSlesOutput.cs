using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Outputs.OpenSLES;

/// <summary>
/// OpenSL ES 音频输出（Android），平台扩展。
/// </summary>
/// <remarks>
/// <para>职责：通过 Android NDK OpenSL ES API 直接播放 PCM 数据（libOpenSLES.so）。
/// 作为 AAudio 的低版本与兼容回退。</para>
/// <para><b>异步策略</b>：</para>
/// <list type="bullet">
/// <item><see cref="InitializeAsync"/>：接口契约，同步执行引擎/混音/播放器创建后返回 <see cref="Task.CompletedTask"/>。
/// 全部为 NDK 同步原生调用，无 I/O 可 await，<b>非伪异步</b>（不加 <c>async</c> 关键字、方法体无 <c>await</c>）。</item>
/// <item><see cref="Initialize"/>：同步，构建 PCM 格式/数据源/数据汇并创建播放器。</item>
/// <item><see cref="Submit"/>：同步边界（原生调用），拷贝 PCM 到原生缓冲并 <c>Enqueue</c>；缓冲满时由缓冲队列计数做背压（阻塞等待）。</item>
/// <item><see cref="Pause"/>/<see cref="Resume"/>/<see cref="Flush"/>：同步，SetPlayState(PAUSED/PLAYING)/BufferQueue.Clear。</item>
/// <item><see cref="GetPlaybackPosition"/>：同步，主时钟消费记账（首帧 PTS 锚点 + 已完成缓冲采样数），
/// 等价 AudioTrack.playbackHeadPosition 语义；<see cref="IAudioOutput.GetPlaybackPositionDirect"/> 默认转发至此。
/// 不读 SLPlayItf::GetPosition（厂商设备半冻结值不可信）。</item>
/// <item><see cref="Dispose"/>：同步快速释放，Destroy 所有 NDK 对象。</item>
/// <item><see cref="DisposeAsync"/>：接口契约，委托 <see cref="Dispose"/> + 返回 <see cref="ValueTask.CompletedTask"/>，非伪异步。</item>
/// </list>
/// <para><b>线程安全</b>：Submit 的缓冲交接与 Pause/Resume/Flush/Dispose 通过 _gate 互斥；
/// 背压等待按周期检查暂停与释放状态，避免设备停止消费时永久阻塞。</para>
/// <para><b>所有权</b>：Submit 不接管帧所有权、不 Dispose 帧，调用方负责 Return 到 FramePool 或 Dispose。</para>
/// <para><b>AOT 兼容</b>：sealed 类；NDK 互操作走 <c>LibraryImport</c> + 方法表 vtable 委托封送（<c>GetDelegateForFunctionPointer</c>），
/// 零反射；IID 经 <c>NativeLibrary.TryGetExport</c> + <c>Marshal.ReadIntPtr</c> 取得，无动态代码。</para>
/// <para><b>平台边界</b>：仅 Android 有效；非 Android 调用抛 <see cref="PlatformNotSupportedException"/>。编译期跨平台可编译。</para>
/// </remarks>
[SupportedOSPlatform("Android")]
internal sealed unsafe partial class OpenSlesOutput : IAudioOutput
{
    private readonly ILogger<OpenSlesOutput> _logger;

    public OpenSlesOutput(ILogger<OpenSlesOutput> logger)
    {
        _logger = logger;
    }

    // OpenSL ES 常量（NDK OpenSLES.h）
    private const int SL_RESULT_SUCCESS = 0;
    private const uint SL_BOOLEAN_FALSE = 0; // SLboolean = SLuint32（32 位，OpenSLES.h:73）
    private const uint SL_BOOLEAN_TRUE = 1;
    private const uint SL_DATAFORMAT_PCM = 0x00000002; // NDK OpenSLES.h:308（Android 头 PCM=2、MIME=1，与 Khronos 规范相反；取 1 会被当 MIME 解析）
    private const uint SL_DATALOCATOR_ANDROIDSIMPLEBUFFERQUEUE = 0x800007BD;
    private const uint SL_DATALOCATOR_OUTPUTMIX = 0x00000004;
    private const uint SL_SAMPLINGRATE_44_1 = 44100000; // milliHz
    private const uint SL_SAMPLINGRATE_48 = 48000000;
    private const uint SL_PCMSAMPLEFORMAT_FIXED_8 = 8;
    private const uint SL_PCMSAMPLEFORMAT_FIXED_16 = 16;
    private const uint SL_PCMSAMPLEFORMAT_FIXED_32 = 32;
    private const uint SL_SPEAKER_FRONT_LEFT = 0x00000001;
    private const uint SL_SPEAKER_FRONT_RIGHT = 0x00000002;
    private const uint SL_BYTEORDER_LITTLEENDIAN = 0x00000002; // NDK OpenSLES.h:321（BIGENDIAN=1、LITTLEENDIAN=2；取 1 会报 "unsupported byte order 1"）
    private const uint SL_PLAYSTATE_STOPPED = 0x00000001; // NDK OpenSLES.h（STOPPED=1、PAUSED=2、PLAYING=3）
    private const uint SL_PLAYSTATE_PAUSED = 0x00000002;
    private const uint SL_PLAYSTATE_PLAYING = 0x00000003;

    // vtable 槽位（对照 NDK OpenSLES.h 布局）
    // SLObjectItf_: Realize(0) Resume(1) GetState(2) GetInterface(3) RegisterCallback(4)
    //               AbortAsyncOperation(5) Destroy(6) SetPriority(7) ...
    // SLEngineItf_: CreateLEDDevice(0) CreateVibraDevice(1) CreateAudioPlayer(2)
    //               CreateAudioRecorder(3) CreateMidiPlayer(4) CreateListener(5)
    //               Create3DGroup(6) CreateOutputMix(7) CreateMetadataExtractor(8) ...
    private const int SLOT_Object_Realize = 0;
    private const int SLOT_Object_GetInterface = 3;
    private const int SLOT_Object_Destroy = 6;
    private const int SLOT_Engine_CreateAudioPlayer = 2;
    private const int SLOT_Engine_CreateOutputMix = 7;
    private const int SLOT_Play_SetPlayState = 0;
    private const int SLOT_BQ_Enqueue = 0;
    private const int SLOT_BQ_Clear = 1;
    private const int SLOT_BQ_RegisterCallback = 3;
    private const int SLOT_Volume_SetVolumeLevel = 0;

    // 在途缓冲深度：设备 BufferQueue 缓冲深度 = MaxInFlightBuffers x 单缓冲时长。
    // 深度须覆盖音频解码阶段的零提交窗口（解码输出轮询等待 + JNI 开销）与 CPU 调度抖动，
    // 避免周期性欠载。加深仅增加等量常驻内存与呈现延迟，对 A/V 同步无影响（视频按 master 呈现）。
    private const int MaxInFlightBuffers = 8;
    private const int BackpressurePollIntervalMs = 100;

    // NDK 对象（SLObjectItf = void**，以 IntPtr 持有方法表指针）
    private IntPtr _engineObject;
    private IntPtr _outputMixObject;
    private IntPtr _playerObject;
    private IntPtr _engineItf;
    private IntPtr _playItf;
    private IntPtr _bqItf;
    private IntPtr _volumeItf;

    private readonly object _gate = new();
    private bool _initialized;
    private bool _disposed;
    private volatile bool _paused;
    private int _sampleRate;
    private int _channels;
    private float _volume = 1.0f;

    // 缓冲池 + 背压信号
    private readonly ConcurrentQueue<NativeBuffer> _freeBuffers = new();
    private readonly ConcurrentQueue<NativeBuffer> _inFlightBuffers = new();
    private readonly SemaphoreSlim _backpressure = new(MaxInFlightBuffers, MaxInFlightBuffers);
    private GCHandle _thisHandle;
    private BufferQueueCallback? _bqCallback; // 保持存活，防止 GC

    /// <summary>原生 PCM 缓冲（指针 + 实际分配字节数）。</summary>
    /// <remarks>容量必须随指针一起流转：同一格式下帧长会变化（解码残帧、重采样输出长度抖动），
    /// 只记指针会让复用时按新帧长写入旧分配，造成原生堆越界写。</remarks>
    private readonly record struct NativeBuffer(IntPtr Ptr, int Capacity);

    // 主时钟记账（ExoPlayer AudioSink 范式：消费帧数 + 首帧媒体 PTS 锚点）。
    // 不读 SLPlayItf::GetPosition：部分厂商设备返回半冻结值（间歇小幅推进后长时间停滞），不可作主时钟。
    // 自身记账（等价 AudioTrack.playbackHeadPosition + 锚点）设备无关、单调 1x 实时，
    // 暂停自然冻结、欠载自然停摆——主时钟所需全部性质。
    private long _framesConsumed;                    // 已播完的采样数（Interlocked）
    private long _anchorMediaTicks = long.MinValue;  // 首个提交帧的媒体 PTS（哨兵=尚未提交）
    private readonly ConcurrentQueue<int> _inFlightSamples = new(); // 与 _inFlightBuffers 严格同序的每缓冲采样数

    // 记账时钟平滑插值：消费步进随缓冲完成回调发生（阶梯信号），视频呈现时刻若直接消费
    // 该阶梯值，会被量化到回调边界（正负一个缓冲时长），呈现节拍随之抖动。插值 = 步进值 +
    // 距最近一次步进的真实流逝（1x 实时），并封顶一个缓冲时长：欠载/回调停摆时时钟冻结在
    // "已播完 + 至多一个在途缓冲"，绝不越过实际可闻位置漂移。暂停期间插值关闭。
    private long _lastStepQpc;      // 最近一次消费步进时刻（Volatile 读写；0=尚未步进）
    private int _lastBufferSamples; // 最近一个完成缓冲的采样数（插值封顶用）

    // 节拍仪表（欠载定位）：完成回调到达间隔 约等于 单缓冲时长为健康（队列常满，mixer 1x 消费）。
    // 间隔超出 capMs 时必须区分两种成因：在途缓冲已排空 = 设备没数据可播（喂帧被饿，可闻）；
    // 在途仍有缓冲 = 回调线程调度延迟，由在途缓冲吸收，不可闻。两者分开计数，避免把抖动误报成欠载。
    // 全部字段在回调线程 _gate 内读写（步进与状态输出同处持锁），零额外锁开销。
    private long _pacePrevStepQpc;      // 上一次步进时刻（0=无前值，跳过首个间隔）
    private long _paceWindowStartQpc;   // 状态窗口起点（5s 滚动；0=未开窗）
    private int _paceStepCount;         // 窗口内回调步进数
    private double _paceIntervalSumMs;  // 窗口内回调间隔和（均值分母 = 步进数）
    private double _paceIntervalPeakMs; // 窗口内回调间隔峰值
    private int _underrunCount;         // 窗口内真实欠载事件数（回调到达时在途缓冲已排空）
    private double _underrunDebtMs;     // 窗口内真实欠载累计时长（间隔超出 capMs 的部分）
    private int _callbackLateCount;     // 窗口内回调迟到次数（间隔超 1.25xcapMs 但在途仍有缓冲）
    private int _paceInFlightMin = int.MaxValue; // 窗口内在途缓冲最小值：=0 即设备完全排空（喂帧被饿实锤）；
                                                 // >0 而间隔仍拉伸 -> 回调调度延迟路径
    private volatile bool _clockRunning; // 播放中（Resume 置位；Pause/重播复位清除）

    /// <inheritdoc/>
    public void Pause()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_gate)
        {
            _paused = true;
            if (!_initialized || _playItf == IntPtr.Zero) return;
            var setState = GetVTable<SLResult_UintDelegate>(_playItf, SLOT_Play_SetPlayState);
            // PAUSED 保留播放头与在途缓冲，恢复后从未播缓冲继续播放。
            int result = setState(_playItf, SL_PLAYSTATE_PAUSED);
            if (result != SL_RESULT_SUCCESS)
                throw new InvalidOperationException($"OpenSL ES Pause 失败，code={result}。");
            _clockRunning = false; // 暂停期间关闭时钟插值（记账值本身随回调停摆自然冻结）
        }
    }

    /// <inheritdoc/>
    public void Resume()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_gate)
        {
            // 即使尚未惰性初始化也必须清除暂停标志，否则后续首帧 Submit 会被 _paused 永久拦截。
            _paused = false;
            if (!_initialized || _playItf == IntPtr.Zero) return;
            var setState = GetVTable<SLResult_UintDelegate>(_playItf, SLOT_Play_SetPlayState);
            int result = setState(_playItf, SL_PLAYSTATE_PLAYING);
            if (result != SL_RESULT_SUCCESS)
                throw new InvalidOperationException($"OpenSL ES Resume 失败，code={result}。");
            // 重新武装插值：步进锚点重置为当前时刻，避免恢复瞬间读到暂停期累积的陈旧流逝。
            _clockRunning = true;
            Volatile.Write(ref _lastStepQpc, System.Diagnostics.Stopwatch.GetTimestamp());
        }
    }

    /// <inheritdoc/>
    public void Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_gate)
        {
            _paused = true;
            if (!_initialized || _bqItf == IntPtr.Zero) return;
            // 清队、在途回收与背压释放必须在同一 _gate 临界区内完成，避免与完成回调并发超发票数。
            ClearQueueAndReleaseInFlightLocked();
            // 主时钟记账归零：锚点回哨兵使定位后首帧重新锚定，消费数与插值状态一并复位。
            Interlocked.Exchange(ref _anchorMediaTicks, long.MinValue);
            Interlocked.Exchange(ref _framesConsumed, 0);
            _clockRunning = false;
            Volatile.Write(ref _lastStepQpc, 0);
            _lastBufferSamples = 0;
            _pacePrevStepQpc = 0; // 重置后首个间隔无前值，跳过（防 Flush 间隙被误计欠载）
        }
    }

    private void ThrowIfSubmissionCanceled()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_paused)
            throw new OperationCanceledException("OpenSL ES 输出已暂停或停止。");
    }

    /// <summary>清空原生队列、回收在途缓冲并归还对应背压许可。调用方须持有 <c>_gate</c>。</summary>
    private void ClearQueueAndReleaseInFlightLocked()
    {
        if (_bqItf != IntPtr.Zero)
            GetVTable<SLResult_VoidDelegate>(_bqItf, SLOT_BQ_Clear)(_bqItf);

        int drained = 0;
        while (_inFlightBuffers.TryDequeue(out NativeBuffer buf))
        {
            _freeBuffers.Enqueue(buf);
            drained++;
        }
        _inFlightSamples.Clear();
        if (drained > 0)
            _backpressure.Release(drained);
    }
}
