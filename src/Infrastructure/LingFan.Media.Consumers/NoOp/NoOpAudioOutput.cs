using System.Threading;
using System.Threading.Tasks;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Consumers;

/// <summary>
/// 无头 / 服务端场景的空音频输出：不打开音频设备、不初始化 WASAPI、<see cref="Submit"/> 为 no-op。
/// 供无 <c>VideoView</c> / 无音频设备场景替代具体音频输出，使 <c>MediaPlayer</c> 在无头下正常初始化与运行
/// （对称件：<see cref="NoOpVideoRenderer"/> 解决“无 GPU 设备”，本类解决“无音频设备”）。
/// </summary>
/// <remarks>
/// <para>无头消费模式下，视频帧经 <see cref="IMediaPlayer.VideoFrameAvailable"/> 流向计算 sink，
/// 音频帧被本输出静默丢弃——完全不依赖音频硬件，可在无音频端点 / CI 环境运行。</para>
/// <para>实现 <see cref="IAudioOutput"/>（: <see cref="IMediaComponent"/> = <see cref="IDisposable"/> + <see cref="IAsyncDisposable"/>），生命周期闭环无原生资源。</para>
/// <para>AOT 兼容：<see langword="sealed"/>、无反射、无 P/Invoke。</para>
/// </remarks>
public sealed class NoOpAudioOutput : IAudioOutput, IRealtimePacedOutput
{
    private float _volume = 1.0f;
    private bool _paceRealTime = true;
    private volatile bool _paused;

    // 无头实时节流锚点：以「首帧提交时刻(wall)」为基准，按「已提交采样数 / 采样率」推算真实播放进度。
    // 不依赖帧 Timestamp/Duration：MF 解封装/解码器给出的时间戳可能不可靠（全 0 或基于压缩包）。
    // 依赖它们会使节流延时恒为非正数，音频瞬间提交完毕并把主时钟推到片尾，管线随即 EOF。
    private DateTime _anchorWall = default;
    private bool _anchored;
    private long _submittedSamples;
    private int _sampleRate;
    // 本遍播放首帧媒体 PTS 锚点（long.MinValue=尚无提交）：GetPlaybackPosition 以此为基准，
    // 使真实播放游标模式下定位/重播后主时钟随新位置回退（节流仍按墙钟锚点，两者职责分离）。
    private long _anchorMediaTicks = long.MinValue;
    // 暂停窗口补偿：暂停期间墙钟继续走，恢复后把锚点后移暂停时长，
    // 否则恢复瞬间节流目标已落后墙钟一个暂停窗口，音频以追赶速度连续提交（主时钟前跳、视频整批误判落后）。
    private DateTime _pauseStartWall;
    private TimeSpan _pausedAccum = TimeSpan.Zero;

    /// <inheritdoc />
    public void Initialize(int sampleRate, int channels)
    {
        _sampleRate = sampleRate;
        Interlocked.Exchange(ref _submittedSamples, 0);
        Interlocked.Exchange(ref _anchorMediaTicks, long.MinValue);
        _anchored = false;
    }

    /// <inheritdoc />
    /// <remarks>
    /// 模拟真实音频输出的实时背压：以首帧提交的墙钟时刻为锚点、按已提交采样数推算的真实进度阻塞提交，
    /// 使音频管线（单线程 decode->submit 循环）被实时限速，主时钟随真实时间推进。
    /// 主时钟由音频管线 <c>OnAudioFrameSubmitted</c> 驱动（基准 = 帧结束时间戳）；
    /// 若无背压，无头下音频瞬间提交完毕、主时钟直接到达片尾，视频帧全部被判落后丢弃，sink 收不到帧。
    /// 阻塞语义与 <see cref="IAudioOutput"/> 契约一致（缓冲满时同步阻塞背压是正常机制，非伪异步）。
    /// </remarks>
    public void Submit(AudioFrame frame)
    {
        // 最快模式：不实时节流，瞬时返回，尽快处理完（转码 / 离线 ML）。
        // 媒体锚点仍须记录：真实播放游标模式按 GetPlaybackPosition 判定收尾。
        if (!_paceRealTime)
        {
            Interlocked.CompareExchange(ref _anchorMediaTicks, frame.Timestamp.Ticks, long.MinValue);
            return;
        }

        // 兜底：若初始化时采样率未就绪（如 AAC 在 avcodec_open2 后 ctx->sample_rate 仍为 0，
        // 解码器 OutputSampleRate 透传为 0），改用帧自带的采样率（解码后 avFrame->sample_rate 恒正确）
        // 做实时背压；否则已播放时长恒为 0，节流不生效，音频瞬间提交完毕并把主时钟推到片尾。
        if (_sampleRate <= 0 && frame.SampleRate > 0)
            _sampleRate = frame.SampleRate;

        // 媒体锚点：本遍首帧的媒体 PTS（Flush/重播后复位，下一帧重新锚定）
        Interlocked.CompareExchange(ref _anchorMediaTicks, frame.Timestamp.Ticks, long.MinValue);

        // 锚定首帧：记录「首帧在此墙钟时刻开始消费」，后续以「累计提交采样数 / 采样率」推算真实播放进度。
        // MF 解封装/解码器给出的帧 Timestamp/Duration 可能不可靠（全 0 或基于压缩包大小），以它为锚点会使节流延时恒为非正数；
        // 「累计采样 / 采样率」与采样率强绑定、与帧时间戳无关，实时节奏恒定，
        // 与真实 WASAPI 由硬件节奏限速语义一致。
        if (!_anchored)
        {
            _anchored = true;
            _anchorWall = DateTime.UtcNow;
            _pausedAccum = TimeSpan.Zero;
            Interlocked.Exchange(ref _submittedSamples, 0);
            // 首帧即本遍起点：计入其采样数，游标覆盖完整媒体时长（含首帧），流末收尾门控可达
            Interlocked.Add(ref _submittedSamples, frame.FrameCount);
            return;
        }

        Interlocked.Add(ref _submittedSamples, frame.FrameCount);
        var played = _sampleRate > 0 ? (double)_submittedSamples / _sampleRate : 0d;
        var target = _anchorWall + _pausedAccum + TimeSpan.FromSeconds(played);
        var delay = target - DateTime.UtcNow;
        if (delay > TimeSpan.Zero)
            Thread.Sleep(delay);
    }

    /// <inheritdoc />
    public void Pause()
    {
        if (_paused)
            return;
        _paused = true;
        _pauseStartWall = DateTime.UtcNow;
    }

    /// <inheritdoc />
    public void Resume()
    {
        if (!_paused)
            return;
        _paused = false;
        // 锚点后移整个暂停窗口：恢复后节流目标与暂停前连续，不追赶。
        _pausedAccum += DateTime.UtcNow - _pauseStartWall;
    }

    /// <inheritdoc />
    public void Flush()
    {
        _anchored = false;
        _pausedAccum = TimeSpan.Zero;
        Interlocked.Exchange(ref _submittedSamples, 0);
        Interlocked.Exchange(ref _anchorMediaTicks, long.MinValue);
    }

    /// <inheritdoc />
    public void ResetPlaybackClock()
    {
        Interlocked.Exchange(ref _submittedSamples, 0);
        Interlocked.Exchange(ref _anchorMediaTicks, long.MinValue);
        _anchored = false;
        _pausedAccum = TimeSpan.Zero;
    }

    /// <inheritdoc />
    public TimeSpan GetPlaybackPosition()
    {
        // 与 Submit 的实时节奏同源：本遍首帧媒体 PTS + 已提交采样数/采样率 = 当前播放位置。
        // 返回常量零会让把它当主时钟源的播放器主时钟永不推进（位置恒 0、画面靠停摆降级出帧）；
        // 不带媒体锚点则定位后游标不回退，真实播放游标模式的收尾门控永远到不了新位置的片尾。
        var sampleRate = _sampleRate;
        if (sampleRate <= 0)
            return TimeSpan.Zero;
        long anchor = Interlocked.Read(ref _anchorMediaTicks);
        if (anchor == long.MinValue)
            return TimeSpan.Zero;

        long consumedTicks = (long)(Interlocked.Read(ref _submittedSamples) * (double)TimeSpan.TicksPerSecond / sampleRate);
        return TimeSpan.FromTicks(anchor + consumedTicks);
    }

    /// <inheritdoc />
    public TimeSpan Latency => TimeSpan.Zero;

    /// <inheritdoc />
    public float Volume
    {
        get => _volume;
        set => _volume = value;
    }

    /// <inheritdoc />
    public bool PaceRealTime
    {
        set => _paceRealTime = value;
    }

    /// <inheritdoc />
    public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;

    /// <inheritdoc />
    public void Dispose() { }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
