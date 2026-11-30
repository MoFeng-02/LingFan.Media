using System.Text.Json;
using System.Text.Json.Serialization;
using LingFan.Media.Abstractions;

namespace AppleHeadlessProbe.Evidence;

/// <summary>
/// 会话观测器：状态机事件流（JSONL）、周期指标（CSV）与自然结束/错误信号。
/// </summary>
/// <remarks>
/// <para>状态事件来自 <see cref="IMediaPlayer.StateChanged"/>，逐条追加 states.jsonl（一行一事件，
/// 含墙钟毫秒），供证据包内完整还原「启动->播放->结束」的状态轨迹。</para>
/// <para>周期指标由主循环调用 <see cref="Sample"/> 写入 metrics.csv（位置/状态/累计帧数），
/// 帧率不在此推算——由 frames.csv 的 PTS 与墙钟离线计算，避免观测口径混淆。</para>
/// <para>事件回调在管线线程触发，文件追加用轻量锁串行化；写为同步诊断 I/O，不引入异步生命周期。</para>
/// </remarks>
internal sealed class SessionEvidence : IDisposable
{
    private readonly object _gate = new();
    private readonly StreamWriter _states;
    private readonly StreamWriter _metrics;
    private readonly long _startWall = Environment.TickCount64;

    private volatile bool _ended;
    private volatile string? _fatalError;

    /// <summary>是否已观测到自然 Ended。</summary>
    public bool Ended => _ended;

    /// <summary>致命错误消息（ErrorOccurred 且 IsFatal；无错误为 null）。</summary>
    public string? FatalError => _fatalError;

    /// <summary>构造会话观测器并创建事件/指标文件。</summary>
    /// <param name="evidenceDir">证据包根目录（logs 子目录须已存在或可创建）。</param>
    public SessionEvidence(string evidenceDir)
    {
        string logs = Path.Combine(evidenceDir, "logs");
        Directory.CreateDirectory(logs);
        _states = new StreamWriter(Path.Combine(logs, "states.jsonl")) { AutoFlush = true };
        _metrics = new StreamWriter(Path.Combine(logs, "metrics.csv")) { AutoFlush = false };
        _metrics.WriteLine("wall_ms,position_seconds,state,video_frames,audio_callbacks,dropped");
    }

    /// <summary>挂接播放器事件（订阅须在 OpenAsync 之前，保证捕获全部状态迁移）。</summary>
    /// <param name="player">被测播放器。</param>
    public void Attach(IMediaPlayer player)
    {
        ArgumentNullException.ThrowIfNull(player);
        player.StateChanged += OnStateChanged;
        player.ErrorOccurred += OnError;
    }

    /// <summary>写一行周期指标（主循环每秒调用一次）。</summary>
    /// <param name="player">被测播放器。</param>
    /// <param name="videoFrames">累计视频帧数。</param>
    /// <param name="audioCallbacks">累计音频回调数。</param>
    public void Sample(IMediaPlayer player, long videoFrames, long audioCallbacks)
    {
        lock (_gate)
        {
            _metrics.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{Environment.TickCount64 - _startWall},{player.Position.TotalSeconds:F3},{player.State},{videoFrames},{audioCallbacks},{player.VideoDroppedFrames}"));
        }
    }

    private void OnStateChanged(object? sender, MediaStateChangedEventArgs e)
    {
        if (e.NewState == MediaState.Ended) _ended = true;
        lock (_gate)
        {
            _states.WriteLine(JsonSerializer.Serialize(new StateEvent(
                Environment.TickCount64 - _startWall, e.OldState.ToString(), e.NewState.ToString()),
                ProbeJsonContext.Default.StateEvent));
        }
        Console.WriteLine($"[STATE] {e.OldState} → {e.NewState} (+{Environment.TickCount64 - _startWall}ms)");
    }

    private void OnError(object? sender, MediaErrorEventArgs e)
    {
        if (e.IsFatal) _fatalError = e.Message;
        lock (_gate)
        {
            _states.WriteLine(JsonSerializer.Serialize(new ErrorEvent(
                Environment.TickCount64 - _startWall, e.ErrorCode.ToString(), e.Message, e.IsFatal),
                ProbeJsonContext.Default.ErrorEvent));
        }
        Console.WriteLine($"[ERROR] {e.ErrorCode}: {e.Message} (fatal={e.IsFatal})");
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_gate)
        {
            _metrics.Flush();
            _metrics.Dispose();
            _states.Dispose();
        }
    }

    internal sealed record StateEvent(long WallMs, string From, string To);
    internal sealed record ErrorEvent(long WallMs, string Code, string Message, bool Fatal);
}

/// <summary>证据 JSON 的源生成序列化上下文（AOT 合规：零反射序列化）。</summary>
[JsonSerializable(typeof(SessionEvidence.StateEvent))]
[JsonSerializable(typeof(SessionEvidence.ErrorEvent))]
[JsonSerializable(typeof(ProbeManifest))]
[JsonSerializable(typeof(Verdict.ProbeVerdict))]
internal sealed partial class ProbeJsonContext : JsonSerializerContext
{
}