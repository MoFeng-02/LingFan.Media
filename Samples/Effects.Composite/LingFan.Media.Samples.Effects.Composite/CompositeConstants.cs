using System.Diagnostics;
using System.Globalization;

namespace LingFan.Media.Samples.Effects.Composite;

/// <summary>Shared constants and small formatting helpers of the composite effect sample.</summary>
internal static class CompositeConstants
{
    public const string SampleId = "effects.composite";
    public const string SampleName = "Composite Effect (Chain + Overlay)";
    public const string SampleVersion = "0.1.0";

    public static string FormatNumber(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    public static double TicksToMs(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
}
