using System.Diagnostics;

namespace LingFan.Media.Core;

/// <summary>毫秒与平台单调时钟单位之间的换算。</summary>
internal static class StopwatchTime
{
    /// <summary>把毫秒转换为指定频率下的时钟单位。</summary>
    /// <param name="milliseconds">毫秒数。</param>
    /// <param name="frequency">每秒时钟单位数，须为正数。</param>
    /// <returns>对应的时钟单位数。</returns>
    internal static long FromMilliseconds(double milliseconds, long frequency)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frequency);
        return (long)(milliseconds * frequency / 1000.0);
    }

    /// <summary>把时钟单位差转换为毫秒。</summary>
    /// <param name="timestampDelta">同一单调时钟的单位差。</param>
    /// <param name="frequency">每秒时钟单位数，须为正数。</param>
    /// <returns>对应的毫秒数。</returns>
    internal static double ToMilliseconds(long timestampDelta, long frequency)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frequency);
        return timestampDelta * 1000.0 / frequency;
    }

    /// <summary>把毫秒转换为当前平台的时钟单位。</summary>
    /// <param name="milliseconds">毫秒数。</param>
    /// <returns>对应的时钟单位数。</returns>
    internal static long FromMilliseconds(double milliseconds)
        => FromMilliseconds(milliseconds, Stopwatch.Frequency);

    /// <summary>把当前平台的时钟单位差转换为毫秒。</summary>
    /// <param name="timestampDelta">同一单调时钟的单位差。</param>
    /// <returns>对应的毫秒数。</returns>
    internal static double ToMilliseconds(long timestampDelta)
        => ToMilliseconds(timestampDelta, Stopwatch.Frequency);
}
