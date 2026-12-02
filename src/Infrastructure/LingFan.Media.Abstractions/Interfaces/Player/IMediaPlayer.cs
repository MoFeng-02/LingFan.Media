namespace LingFan.Media.Abstractions;

/// <summary>
/// 最高层媒体播放器接口。
/// </summary>
/// <remarks>
/// <para>线程安全：公共方法线程安全，可在任意线程调用。</para>
/// <para>CancellationToken 传播策略：</para>
/// <list type="bullet">
/// <item>需要 CT 的方法：OpenAsync / StopAsync / SeekAsync</item>
/// <item>不需要 CT 的方法：PlayAsync / PauseAsync——不接 CT 是有意为之：这两个方法签名上不提供取消，
/// 实现内部可能仍含等待（seek 复位、管线启停），失败经 <see cref="ErrorOccurred"/> 上报而非靠取消令牌</item>
/// </list>
/// </remarks>
public interface IMediaPlayer : IDisposable, IAsyncDisposable
{
    /// <summary>打开媒体源。支持取消。</summary>
    /// <param name="source">媒体源。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>表示打开操作的任务；失败时抛出异常（致命错误通道，见 <see cref="ErrorOccurred"/> remarks）。</returns>
    Task OpenAsync(IMediaSource source, CancellationToken ct = default);

    /// <summary>开始播放（纯内存状态转换，无 CT）。</summary>
    /// <remarks>
    /// <para><b>前置条件</b>：媒体源须已成功打开，且状态处于就绪（Idle）/Paused/Stopped/Ended；
    /// 未打开、Opening/Buffering/Error 态调用抛 <see cref="InvalidOperationException"/>（不启动管线、不改状态）。</para>
    /// <para><b>幂等</b>：Playing 态重复调用直接返回，不重启管线。</para>
    /// <para><b>失败语义</b>：守卫拒绝抛异常（不发错误事件）；启动过程中的失败经
    /// <see cref="ErrorOccurred"/> 上报、不抛出（与既有行为一致）。</para>
    /// </remarks>
    /// <returns>表示播放启动操作的任务；启动过程中的失败经 <see cref="ErrorOccurred"/> 上报。</returns>
    Task PlayAsync();

    /// <summary>暂停播放（纯内存状态转换，无 CT）。</summary>
    /// <returns>表示暂停状态转换的任务。</returns>
    Task PauseAsync();

    /// <summary>停止播放。不阻塞、不等待管线线程退出；<paramref name="ct"/> 当前不受理（保留位）。</summary>
    /// <remarks>
    /// <para><b>实现现状</b>：当前实现只下发停止请求并返回已完成的 Task，<b>完全忽略 <paramref name="ct"/></b>，
    /// 也不等待解码/渲染线程真正退出——停止是异步完成的。保留该参数是为了将来支持「等待式停止」时不破坏签名。</para>
    /// <para>因此调用方不得把本方法返回视为「管线线程已停」的凭据；需要该保证时应自行等待或重新
    /// <see cref="OpenAsync"/>。</para>
    /// </remarks>
    /// <param name="ct">取消令牌（保留位，当前实现不受理，见 remarks）。</param>
    /// <returns>下发停止请求后即完成的任务；<b>不</b>代表管线线程已退出。</returns>
    Task StopAsync(CancellationToken ct = default);

    /// <summary>定位到指定位置。支持取消。</summary>
    /// <remarks>
    /// <para><b>失败语义</b>：定位失败必须<b>抛异常</b>而不是静默返回——当前实现先触发
    /// <see cref="ErrorOccurred"/>（<c>SeekFailed</c>）再抛出原异常，调用方据此可只处理异常、
    /// 也可只订阅事件。</para>
    /// <para><b>前置条件</b>：媒体源须已成功打开且状态非 Opening/Error——此时没有可定位的解封装器，
    /// 定位无从执行。违反前置条件抛 <see cref="InvalidOperationException"/>（守卫拒绝，不发错误事件、
    /// 不动时钟与缓冲）。</para>
    /// <para><b>精度</b>：上层只承诺「已下发定位请求」，落点精度由解封装器决定
    /// （见 <c>IMediaDemuxer.SeekAsync</c> 的返回值语义）。</para>
    /// </remarks>
    /// <param name="position">目标位置。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>表示定位操作的任务；定位失败抛出异常（见 remarks）。</returns>
    Task SeekAsync(TimeSpan position, CancellationToken ct = default);

    /// <summary>当前播放状态。</summary>
    MediaState State { get; }

    /// <summary>当前播放位置（从 Clock 读取）。</summary>
    TimeSpan Position { get; }

    /// <summary>媒体总时长。</summary>
    TimeSpan Duration { get; }

    /// <summary>音量 (0.0~1.0)。</summary>
    float Volume { get; set; }

    /// <summary>是否静音。</summary>
    bool IsMuted { get; set; }

    /// <summary>播放速率 (1.0=正常)。</summary>
    /// <remarks>
    /// <para><b>当前限制</b>：倍速只作用于主时钟的自由推进段。含音频轨的会话中，
    /// 主时钟由音频提交进度驱动、音频侧无时间拉伸，设置非 1.0 倍速不会改变实际播放速率
    /// （实现会记录告警披露）；无音频驱动主时钟的会话按缩放后的时钟呈现。</para>
    /// <para>完整倍速（音频保音调时间拉伸 + 主时钟协调）为规划中特性。</para>
    /// </remarks>
    float PlaybackRate { get; set; }

    /// <summary>
    /// 无头 / 服务端处理模式（默认 <see cref="ProcessingMode.RealTime"/>，可切 <see cref="ProcessingMode.Fastest"/>）。
    /// 设 <see cref="ProcessingMode.Fastest"/> 时关掉音视频同步、无头音频输出不实时节流，
    /// 所有视频帧直接放行，适用于转码 / 离线 ML 等越快越好的批量处理场景。
    /// 可在 <see cref="OpenAsync"/> 前后设置；Open 后设置即时生效（同步内存操作，无 I/O）。
    /// </summary>
    ProcessingMode Mode { get; set; }

    /// <summary>当前播放会话（未打开时为 null）。</summary>
    IMediaSession? Session { get; }

    /// <summary>状态变更事件。</summary>
    /// <remarks>只通报状态迁移，不承载错误细节；非法/被忽略的迁移不会触发本事件。</remarks>
    event EventHandler<MediaStateChangedEventArgs> StateChanged;

    /// <summary>错误事件。</summary>
    /// <remarks>
    /// <para>只通报错误，<b>不隐式改变状态</b>：订阅方收到后不得假定 <see cref="State"/> 已变为
    /// <c>Error</c>。</para>
    /// <para>致命错误另有通道——<see cref="OpenAsync"/> 会抛出异常并由实现把状态置为 <c>Error</c>，
    /// 此时本事件与 <see cref="StateChanged"/> 都会出现，但<b>两者先后顺序不作保证</b>，
    /// 订阅方须各自幂等处理，不得依赖次序推断因果。</para>
    /// </remarks>
    event EventHandler<MediaErrorEventArgs> ErrorOccurred;

    /// <summary>位置变更事件。</summary>
    event EventHandler<TimeSpan> PositionChanged;

    /// <summary>字幕帧到达事件（null = 无活动字幕，UI 清除显示）。</summary>
    event EventHandler<SubtitleFrame?> SubtitleReceived;

    /// <summary>
    /// 音频采样数据到达事件（供 AudioVisualizer 等可视化器消费）。
    /// 由音频管线在每帧提交给输出前<b>同步触发</b>（音频管线线程），
    /// 订阅方<b>仅可只读借用</b>传入的 <see cref="AudioFrame"/>：须在其回调内同步拷贝所需数据
    /// （PCM 字节 / 采样格式 / 采样率 / 声道数），<b>不得 Dispose、不得跨线程持有该帧引用</b>。
    /// 未订阅时不触发（零额外开销）。
    /// </summary>
    /// <remarks>事件参数为契约层类型 <see cref="AudioFrame"/>，零外部引用合规。</remarks>
    event Action<AudioFrame>? AudioDataAvailable;

    /// <summary>
    /// 视频帧到达事件（供 Skia 软渲染 Presenter 等消费）。
    /// 由视频管线在 <c>SyncAction.Present</c> 分支、且 UI 已订阅（Skia 模式）时<b>同步触发</b>
    /// （视频管线线程），订阅方<b>仅可只读借用</b>传入的 <see cref="VideoFrame"/>：须在其回调内同步拷贝所需数据
    /// （像素缓冲 / 宽高 / 像素格式），<b>不得 Dispose、不得跨线程持有该帧引用</b>。
    /// 未订阅（D3D11 原生 GPU 模式）时管线直接 Present 到已 Attach 的共享 SwapChain，不触发此事件，保持零额外开销。
    /// </summary>
    /// <remarks>事件参数为契约层类型 <see cref="VideoFrame"/>，零外部引用合规。</remarks>
    event Action<VideoFrame>? VideoFrameAvailable;

    /// <summary>累计视频丢帧数（诊断/可观测性，只读）。含播放末段被同步器判 Drop 而非呈现的尾帧。</summary>
    long VideoDroppedFrames { get; }

    // IDisposable.Dispose() — 同步快速释放兜底
    // IAsyncDisposable.DisposeAsync() — 异步完整释放（推荐）
}
