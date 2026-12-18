namespace LingFan.Media.Backends.OpenHarmony;

/// <summary>
/// OpenHarmony 后端入口（Singleton）。持有全局配置与平台能力标记。
/// </summary>
/// <remarks>
/// <para><b>开箱即用</b>：构造函数不触碰任何原生媒体 API，
/// 原生可用性探测延迟到 <see cref="IsSupportedAsync"/> 或实际 Open/Initialize 时执行：
/// 注册一个后端不等于马上要它的 native 库。</para>
/// <para><b>仅 OpenHarmony 可用</b>：实际平台检查在 demuxer.OpenAsync / decoder.Initialize 内执行
/// （<see cref="OpenHarmonyRuntime.EnsureOpenHarmony"/>），非 OHOS 直接抛
/// <see cref="PlatformNotSupportedException"/>。</para>
/// </remarks>
public sealed class OpenHarmonyBackend
{
    private readonly OpenHarmonyOptions _options;
    private readonly ILogger<OpenHarmonyBackend> _logger;

    /// <summary>后端选项（Singleton，纯 POCO，无原生依赖）。</summary>
    public OpenHarmonyOptions Options => _options;

    /// <summary>初始化 OpenHarmony 后端入口的新实例。</summary>
    /// <param name="options">后端选项。</param>
    /// <param name="loggerFactory">日志工厂。</param>
    public OpenHarmonyBackend(OpenHarmonyOptions options, ILoggerFactory loggerFactory)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = (loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory)))
            .CreateLogger<OpenHarmonyBackend>();
    }

    /// <summary>
    /// 探测当前运行时是否可承载 OpenHarmony 后端。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>是否支持（纯内存判定，返回已完成任务，非伪异步）。</returns>
    public Task<bool> IsSupportedAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        bool supported = OpenHarmonyRuntime.IsOpenHarmony;
        if (!supported)
            _logger.LogDebug("[OHOS] 当前运行时非 OpenHarmony，OpenHarmony 后端不可用");
        return Task.FromResult(supported);
    }
}