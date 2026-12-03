using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.MauiProbe;

/// <summary>
/// 探针内存日志汇：捕获警告及以上级别日志，供状态栏显示。
/// </summary>
/// <remarks>
/// 部分真机（用户版 ROM）默认隐藏应用 logcat，控制台观察通道失效；
/// 本汇把关键告警留在进程内，由状态栏定时读出，作为真机上的替代观察通道。
/// 只保留最近若干条，无界增长不存在。
/// </remarks>
public sealed class ProbeLogSink : ILoggerProvider
{
    private const int Capacity = 6;
    private static readonly ConcurrentQueue<string> Recent = new();
    private static string? _latest;
    private static string? _chainLatest;
    private static string? _diagLatest;

    /// <summary>
    /// 优先返回控件链（VideoView/VideoViewHandler 类别）的最近一条日志，否则返回全局最近告警。
    /// 管线同步类告警会持续刷屏，若只取全局最近一条会淹没链建失败原因。
    /// </summary>
    public static string? LatestWarning => _chainLatest ?? _latest;

    /// <summary>渲染器/解码器诊断（Information 级）最近一条：用于真机确认零拷贝路径与回读像素。</summary>
    public static string? LatestDiag => _diagLatest;

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) => new SinkLogger(categoryName);

    /// <inheritdoc />
    public void Dispose()
    {
    }

    private sealed class SinkLogger(string category) : ILogger
    {
        private readonly string _category = category;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) =>
            logLevel >= LogLevel.Warning
            || _category.Contains("VideoView", StringComparison.Ordinal)
            || (logLevel >= LogLevel.Information && IsDiagCategory(_category));

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            bool isChain = _category.Contains("VideoView", StringComparison.Ordinal);
            bool isDiag = IsDiagCategory(_category);
            if (logLevel < LogLevel.Warning && !isChain && !(isDiag && logLevel >= LogLevel.Information))
                return;

            string line = $"[{_category}] {formatter(state, exception)}";
            if (exception is not null)
                line += $" | {exception.GetType().Name}: {exception.Message}";

            if (logLevel >= LogLevel.Warning)
            {
                Recent.Enqueue(line);
                while (Recent.Count > Capacity && Recent.TryDequeue(out _))
                {
                }

                _latest = line;
            }

            if (isChain)
                _chainLatest = line;
            if (isDiag && logLevel >= LogLevel.Information)
            {
                // 路径判据行（回读像素/解码路径）优先且粘滞：交换成功等后续日志不得淹没它。
                bool discriminator = line.Contains("回读", StringComparison.Ordinal)
                    || line.Contains("路径=", StringComparison.Ordinal);
                if (discriminator || _diagLatest is null)
                    _diagLatest = line;
            }
        }

        private static bool IsDiagCategory(string category) =>
            category.Contains("OpenGLES", StringComparison.Ordinal)
            || category.Contains("MediaCodec", StringComparison.Ordinal);
    }
}