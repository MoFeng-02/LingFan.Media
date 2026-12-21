namespace LingFan.Media.Composition;

/// <summary>
/// 媒体全局配置选项。
/// </summary>
/// <remarks>
/// <para>由 <c>AddLingFanMedia()</c> 读取并注册到
/// <c>IOptions&lt;MediaOptions&gt;</c>。</para>
/// <para>日志配置（<see cref="EnableLogging"/> / <see cref="LogLevel"/>）存储在此对象中，
/// 由消费方应用的 Host 读取后配置实际日志基础设施（<c>AddLogging()</c>）。
/// Extensions 层只依赖 <c>Logging.Abstractions</c>，不引用 <c>Logging</c> 具体实现包。</para>
/// </remarks>
public sealed class MediaOptions
{
    /// <summary>默认视频渲染器工厂类型（如 <c>typeof(D3D11RendererFactory)</c>；null = 取最后注册的渲染器工厂）。</summary>
    /// <remarks>配置为已注册的工厂类型时优先选择该工厂；未匹配任何已注册工厂时记录警告并回退到最后注册者。</remarks>
    public Type? DefaultVideoRenderer { get; set; }

    /// <summary>默认音频输出工厂类型（如 <c>typeof(WasapiOutputFactory)</c>；null = 取最后注册的音频输出工厂）。</summary>
    /// <remarks>配置为已注册的工厂类型时优先选择该工厂；未匹配任何已注册工厂时记录警告并回退到最后注册者。</remarks>
    public Type? DefaultAudioOutput { get; set; }

    /// <summary>
    /// 首选后端名称（null = 无偏好）。
    /// </summary>
    /// <remarks>
    /// <para>取值为后端名（如 <c>"FFmpeg"</c> / <c>"MediaFoundation"</c> / <c>"VLCNative"</c>），大小写不敏感；
    /// 可用 <c>IBackendRegistry.Backends</c> 枚举实际注册的后端名。</para>
    /// <para>命中时该后端组优先于回退记忆（格式级与文件级）作为起点；它只是起点而非白名单——
    /// 该后端打不开时仍会环绕尝试其余后端。未注册的名称按无偏好处理并记录一次警告。</para>
    /// </remarks>
    public string? PreferredBackend { get; set; }

    /// <summary>是否启用硬件解码（默认 true）。</summary>
    public bool EnableHardwareDecode { get; set; } = true;

    /// <summary>是否启用后端自动选择（默认 false）。启用时按已注册后端与平台自动匹配默认视频/音频后端。</summary>
    public bool EnableAutoBackendSelection { get; set; }

    /// <summary>目标缓冲时长（默认 5 秒）。</summary>
    public TimeSpan BufferTargetDuration { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>是否启用日志（默认 true）。</summary>
    public bool EnableLogging { get; set; } = true;

    /// <summary>日志级别（默认 Information）。</summary>
    public LogLevel LogLevel { get; set; } = LogLevel.Information;

    /// <summary>默认音量（0.0~1.0，默认 1.0）。</summary>
    public float DefaultVolume { get; set; } = 1.0f;

    /// <summary>
    /// 将当前实例的属性复制到目标实例。
    /// </summary>
    /// <param name="target">目标实例。</param>
    internal void CopyTo(MediaOptions target)
    {
        ArgumentNullException.ThrowIfNull(target);
        target.DefaultVideoRenderer = DefaultVideoRenderer;
        target.DefaultAudioOutput = DefaultAudioOutput;
        target.PreferredBackend = PreferredBackend;
        target.EnableHardwareDecode = EnableHardwareDecode;
        target.EnableAutoBackendSelection = EnableAutoBackendSelection;
        target.BufferTargetDuration = BufferTargetDuration;
        target.EnableLogging = EnableLogging;
        target.LogLevel = LogLevel;
        target.DefaultVolume = DefaultVolume;
    }
}
