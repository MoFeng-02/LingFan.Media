using System.Diagnostics;
using System.Security.Cryptography;
using LingFan.Media.Samples.Bundle;
using LingFan.Media.Samples.Video;

namespace LingFan.Media.Samples.Effects.Hard;

/// <summary>Writes one output frame and folds its thumbnail into the determinism digest.</summary>
internal static class HardOutput
{
    public static void Write(IVideoWriter writer, RgbaImage image, TimeSpan timestamp,
        IncrementalHash digest, List<double> writeMs, ref long framesOutput)
    {
        long start = Stopwatch.GetTimestamp();
        writer.WriteFrame(image, timestamp);
        writeMs.Add(HardConstants.TicksToMs(Stopwatch.GetTimestamp() - start));
        framesOutput++;
        RgbaImage thumbnail = ImageOps.DownscaleBox(image, 160);
        digest.AppendData(thumbnail.Pixels);
    }
}
