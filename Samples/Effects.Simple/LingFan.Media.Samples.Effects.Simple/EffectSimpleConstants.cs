using System.Diagnostics;
using System.Globalization;

namespace LingFan.Media.Samples.Effects.Simple;

/// <summary>Shared constants and small formatting helpers of the simple effect sample.</summary>
internal static class EffectSimpleConstants
{
    public const string SampleId = "effects.simple";
    public const string SampleName = "Simple Effect (Color Grade)";
    public const string SampleVersion = "0.1.0";

    public static string FormatNumber(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    public static double TicksToMs(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
}
