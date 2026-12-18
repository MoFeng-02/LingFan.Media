using System.Text;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.OpenHarmonyDecodeProbe;

/// <summary>
/// 内存日志收集器：把管线日志追加进报告 StringBuilder（与控制台双通道）。
/// 仅供探针诊断；线程安全（AppendLine 加锁）。
/// </summary>
internal sealed class CollectingLoggerProvider : ILoggerProvider
{
    private readonly StringBuilder _sink;

    /// <summary>用报告缓冲构造收集器。</summary>
    /// <param name="sink">报告缓冲。</param>
    public CollectingLoggerProvider(StringBuilder sink) => _sink = sink;

    /// <inheritdoc/>
    public ILogger CreateLogger(string categoryName) => new CollectingLogger(_sink, categoryName);

    /// <inheritdoc/>
    public void Dispose() { }

    private sealed class CollectingLogger : ILogger
    {
        private readonly StringBuilder _sink;
        private readonly string _category;

        public CollectingLogger(StringBuilder sink, string category)
        {
            _sink = sink;
            _category = category;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Debug;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            string message = formatter(state, exception);
            lock (_sink)
            {
                _sink.Append('[').Append(logLevel).Append("] ").AppendLine(message);
                if (exception is not null) _sink.AppendLine(exception.ToString());
            }
        }
    }
}