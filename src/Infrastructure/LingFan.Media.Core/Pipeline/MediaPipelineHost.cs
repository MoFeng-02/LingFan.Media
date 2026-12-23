using System;

namespace LingFan.Media.Core;

/// <summary>
/// 管线生命周期管理器。VideoPipeline / AudioPipeline 的薄封装，
/// 协调启动/停止/暂停/刷新。
/// </summary>
/// <remarks>
/// <para>Attach/Pause/Stop/Detach 为同步 void（纯内存操作）；
/// StartAsync/FlushAsync/ResumeAfterSeekAsync 为真异步 Task（含启动编排与复位等待）。</para>
/// <para>StartAsync() 同时处理首次启动和恢复暂停（各管线内部区分首启与恢复分支）。</para>
/// <para>Stop() 只调 cts.Cancel，是 O(1) 非阻塞的。线程 join（5s 超时）在 MediaPlayer.DisposeAsync 中处理。</para>
/// <para>管线创建不在 MediaPipelineHost 中——管线由 MediaPlayer 创建（需要 Decoder/Renderer 等 Session 级对象）。</para>
/// <para>MediaPipelineHost 只负责生命周期管理。</para>
/// </remarks>
public sealed partial class MediaPipelineHost
{
    private VideoPipeline? _videoPipeline;
    private AudioPipeline? _audioPipeline;
    private SubtitleProcessor? _subtitleProcessor;

    /// <summary>播放自然完成事件：所有存在的 A/V 管线均耗尽流末后触发。MediaPlayer 据此转 <see cref="MediaState.Ended"/>。</summary>
    public event EventHandler? PlaybackCompleted;

    /// <summary>播放故障事件：任一管线因异常（非取消）退出时转发其原始异常。MediaPlayer 据此上报错误并转 Error 状态。</summary>
    public event EventHandler<Exception>? PlaybackFaulted;

    /// <summary>累计视频丢帧数（诊断/可观测性，只读转发到视频管线）。</summary>
    public long VideoDroppedFrames => _videoPipeline?.DroppedFrames ?? 0;

    // 完成门控：仅聚合 video/audio 两条管线（字幕是显示层、由时钟驱动、不参与完成判定）。
    // 任一管线为 null（纯音频/纯视频媒体）即视为该侧已完成；两侧均完成且未触发过 -> 发 PlaybackCompleted。
    private readonly object _completionLock = new();
    private bool _videoCompleted;
    private bool _audioCompleted;
    private bool _completionRaised;

    // 时长收尾门控（仅实时模式的有限时长媒体启用）：主时钟到达时长后，给解码侧一个限期收尾窗口，
    // 到期强制视频管线按自然完成收尾——避免超实时解码能力的素材把 Ended 拖延数倍时长。
    private TimeSpan _mediaDuration;
    private bool _durationFinaleEnabled;
    private Func<TimeSpan>? _masterClockReader;
    private Timer? _durationFinaleTimer;
    private long _finaleArmQpc;
    private bool _finaleForced;

    /// <summary>时长收尾宽限：主时钟越过时长后等待解码自然收尾的最长时间，到期强制收尾。</summary>
    private static readonly TimeSpan DurationFinaleGrace = TimeSpan.FromSeconds(2);

    /// <summary>
    /// 绑定管线（由 MediaPlayer 在创建管线后调用）。
    /// </summary>
    /// <param name="video">视频管线（可为 null，纯音频媒体）。</param>
    /// <param name="audio">音频管线（可为 null，纯视频媒体）。</param>
    /// <param name="subtitle">字幕处理器（可为 null）。</param>
    public void Attach(VideoPipeline? video, AudioPipeline? audio, SubtitleProcessor? subtitle = null)
    {
        // 重绑定前先退订旧管线（与 Detach 对称）：旧管线晚到事件不得送达本宿主。
        if (_videoPipeline != null)
        {
            _videoPipeline.Completed -= OnPipelineCompleted;
            _videoPipeline.Faulted -= OnPipelineFaulted;
        }
        if (_audioPipeline != null)
        {
            _audioPipeline.Completed -= OnPipelineCompleted;
            _audioPipeline.Faulted -= OnPipelineFaulted;
        }

        _videoPipeline = video;
        _audioPipeline = audio;
        _subtitleProcessor = subtitle;

        if (video != null) video.Completed += OnPipelineCompleted;
        if (audio != null) audio.Completed += OnPipelineCompleted;
        if (video != null) video.Faulted += OnPipelineFaulted;
        if (audio != null) audio.Faulted += OnPipelineFaulted;
        // 字幕无 Completed 事件且不参与完成门控，故不订阅。
    }

    /// <summary>
    /// 管线故障转发：故障与自然完成互斥，故障管线不会再触发 Completed，
    /// 完成聚合（PlaybackCompleted）因此不会发出——由 MediaPlayer 按错误路径收敛状态。
    /// </summary>
    private void OnPipelineFaulted(object? sender, Exception ex)
    {
        // 只受理当前绑定管线的故障：与退订互为纵深防御，旧管线晚到故障（退订竞态）不得污染新会话。
        if (!ReferenceEquals(sender, _videoPipeline) && !ReferenceEquals(sender, _audioPipeline))
            return;

        // 故障后压制时长收尾门控：避免宽限到期把故障管线强制按「自然完成」收尾。
        lock (_completionLock)
        {
            _completionRaised = true;
        }
        PlaybackFaulted?.Invoke(this, ex);
    }

    /// <summary>
    /// 配置时长收尾门控（由 MediaPlayer 在 OpenAsync 装配后调用）。
    /// 实时模式下，若媒体有确定时长（非直播），主时钟到达时长后启动限期收尾窗口：
    /// 窗口内解码自然收尾则走正常完成聚合；到期仍未收尾（典型为超实时解码能力的软解素材，
    /// 解码吞吐远低于播放速率）则强制视频管线按自然完成收尾，使播放按时结束而非拖延数倍时长。
    /// </summary>
    /// <param name="duration">媒体时长；<see cref="TimeSpan.Zero"/> 或负值表示未知/直播，禁用门控。</param>
    /// <param name="masterClockReader">主时钟位置读取委托（与同步器同源）；null 时禁用门控。</param>
    /// <param name="enabled">是否启用（仅实时处理模式应为 true；最快模式不判丢帧、无收尾拖延问题）。</param>
    public void ConfigureDurationFinale(TimeSpan duration, Func<TimeSpan>? masterClockReader, bool enabled)
    {
        lock (_completionLock)
        {
            _mediaDuration = duration;
            _masterClockReader = masterClockReader;
            _durationFinaleEnabled = enabled && duration > TimeSpan.Zero && masterClockReader != null;
        }
    }

    /// <summary>
    /// 启动两条管线（异步编排：视频先起 -> 预滚动 -> 放行首帧门控并等首帧上屏 -> 再启动音频，见方法体注释）。
    /// 同时重置完成门控标志，使重播（Ended -> Playing）能再次正确触发 PlaybackCompleted。
    /// </summary>
    public Task StartAsync() => StartAsync(CancellationToken.None);

    /// <summary>启动两条管线；<paramref name="ct"/> 取消启动编排等待（预滚动/首帧/音频预热）并停止已启动的管线。</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_completionLock)
        {
            _videoCompleted = false;
            _audioCompleted = false;
            _completionRaised = false;
            _finaleForced = false;
            _finaleArmQpc = 0;
        }
        // 时长收尾巡检（见 EnsureDurationFinaleTimer）只处理「音频已完成、视频解码追赶不及」。
        // 无音频轨媒体没有音频完成信号，由视频管线在呈现追平时长时自行收尾（见 PresentLoop）。
        // 纯音频装配（无视频管线）同样合法：跳过视频编排段，仅启动音频管线，
        // 完成信号由音频管线自然 Completed 触发（OnPipelineCompleted 对缺席管线视为已完成）。
        if (_videoPipeline == null && _audioPipeline == null)
            return;
        EnsureDurationFinaleTimer();

        // 启动编排（A/V 启动顺序）：
        //   (1) 视频管线先 Start —— 呈现循环被「首帧门控」挡住，**一帧都不上屏**，
        //      仅让解码生产者提前把帧队列暖起来；
        //   (2) await 视频预滚动（大于等于2 帧或超时）——重播时此等待吸收 demuxer 重定位 + 解码器 Reset 的产出延迟；
        //   (3) **先放行视频门控**（此刻音频设备即将/刚刚启动，主时钟处于「起转瞬态」约等于0）；
        //   (4) 再 await 音频管线启动 —— 主时钟随音频设备从 0 起跑。
        //
        // 关键时序：WASAPI 主时钟在 audio.StartAsync 的 preroll +
        // 校准锁定期间会从 0 爬到一定值（瞬态期返回 约等于0，之后锁定引擎领先偏移
        // 才跳到可闻位置）。若把 SignalAudioReady 放在 (4) 之后（preroll 跑完、校准已锁定），
        // 门控放行时主时钟已明显大于 0 -> 开头一小段 PTS 靠前的帧被 DropThreshold 全判掉，
        // 首帧落到较晚位置。
        // 因此放行放在 (3)：让首帧 PTS=0 在「主时钟约等于0 的瞬态期」就同刻呈现，与首播
        // （首帧 delta约等于0）的无缝行为一致；重播衔接处从 0.0 续上，不会跳到较晚位置。
        // GetPlaybackPositionDirect 在设备未开/瞬态期返回 0（不抛），故提前放行安全。
        _videoPipeline?.Start();
        ct.ThrowIfCancellationRequested();
        if (_videoPipeline != null)
            await _videoPipeline.WaitForPrerollAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        // (3) 在主时钟约等于0（音频设备即将启动的瞬态期）先行放开视频门控。
        _videoPipeline?.SignalAudioReady();

        // (3).5 等视频首帧真正上屏后再启动音频：视频首帧经 D3D11 上传 + vsync 上屏
        // 比音频 WASAPI preroll 出声慢；若不在 (4) 前等待，音频会早于视频首帧出声（用户感知「声音比视频先出」）。
        // 等待期间视频首帧(PTS约等于0)在「主时钟约等于0 瞬态期」已先行呈现，(4) 启动音频时主时钟仍约等于0 -> 音画同源对齐。
        // 带超时兜底(1.5s)，绝不阻塞播放（超时则照常启动音频）。
        if (_videoPipeline != null)
            await _videoPipeline.WaitForFirstFramePresentedAsync(TimeSpan.FromMilliseconds(1500), ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        // (4) 启动音频设备；主时钟随其从 0 起跑。音频失败也保留已放行的视频门控（画面仍能播）。
        if (_audioPipeline != null)
            await _audioPipeline.StartAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        _subtitleProcessor?.Start();
    }

    /// <summary>
    /// 聚合各 A/V 管线的自然完成信号。锁内判定"所有存在的管线均已完成"后，
    /// 单次触发 <see cref="PlaybackCompleted"/>（_completionRaised 去重，防止重复触发）。
    /// </summary>
    private void OnPipelineCompleted(object? sender, EventArgs e)
    {
        lock (_completionLock)
        {
            if (ReferenceEquals(sender, _videoPipeline))
                _videoCompleted = true;
            else if (ReferenceEquals(sender, _audioPipeline))
                _audioCompleted = true;
            else
                return; // 未知发送方（不应发生），忽略以防误判

            bool allDone =
                (_videoPipeline == null || _videoCompleted) &&
                (_audioPipeline == null || _audioCompleted);

            if (allDone && !_completionRaised)
            {
                _completionRaised = true;
                PlaybackCompleted?.Invoke(this, EventArgs.Empty);
            }
        }
    }
}
