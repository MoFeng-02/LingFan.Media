using System.Diagnostics;
using System.Globalization;

namespace LingFan.Media.Samples.Effects.Hard;

/// <summary>Shared constants of the motion-compensated interpolation sample.</summary>
internal static class HardConstants
{
    public const string SampleId = "effects.hard";
    public const string SampleName = "Hard Effect (Motion-Compensated Interpolation)";
    public const string SampleVersion = "0.1.0";

    /// <summary>Output frames per input frame: every input frame plus one interpolated midpoint per adjacent pair.</summary>
    public const int OutputRateMultiplier = 2;

    public static string FormatNumber(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    public static double TicksToMs(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
}
