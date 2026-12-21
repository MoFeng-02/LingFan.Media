using Microsoft.Extensions.Logging;

namespace LingFan.Media.AwAUITools.Android.Logging;

/// <summary>
/// 把 <see cref="ILogger"/> 输出直接写入 Android.Util.Log 的日志提供器。
/// </summary>
/// <remarks>
/// 探针在没有调试器或快速部署时也要能在 logcat 中看到计数与错误；stdout 不一定进入 logcat，
/// 因此统一写 tag <c>DOTNET</c>。命名空间以 Android 结尾会遮蔽平台命名空间，Android.Util 须全限定。
/// </remarks>
internal sealed class LogCatLoggerProvider : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new LogCatLogger(categoryName);

    public void Dispose()
    {
    }

    private sealed class LogCatLogger(string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            global::Android.Util.LogPriority priority = logLevel switch
            {
                LogLevel.Critical => global::Android.Util.LogPriority.Assert,
                LogLevel.Error => global::Android.Util.LogPriority.Error,
                LogLevel.Warning => global::Android.Util.LogPriority.Warn,
                LogLevel.Information => global::Android.Util.LogPriority.Info,
                _ => global::Android.Util.LogPriority.Debug,
            };

            global::Android.Util.Log.WriteLine(priority, "DOTNET", $"{category}: {formatter(state, exception)}");
            if (exception is not null)
                global::Android.Util.Log.WriteLine(priority, "DOTNET", exception.ToString());
        }
    }
}
