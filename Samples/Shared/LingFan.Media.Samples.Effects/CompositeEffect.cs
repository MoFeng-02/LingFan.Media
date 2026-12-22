using LingFan.Media.Samples.Bundle;

namespace LingFan.Media.Samples.Effects;

/// <summary>Parameters of the composite effect chain: colour grade, box blur and vignette.</summary>
public sealed record CompositeChainParameters
{
    /// <summary>Colour grade applied first.</summary>
    public ColorGradeParameters Grade { get; init; } = new() { Brightness = 0.05, Contrast = 1.1, Saturation = 0.9 };

    /// <summary>Box blur radius in pixels; zero skips the blur stage.</summary>
    public int BlurRadius { get; init; } = 4;

    /// <summary>Vignette darkening at the frame corners, 0..1.</summary>
    public double VignetteStrength { get; init; } = 0.35;

    /// <summary>Normalized radius where the vignette starts.</summary>
    public double VignetteStart { get; init; } = 0.5;
}

/// <summary>Runs the multi-stage colour grade, blur and vignette chain over one frame.</summary>
public static class CompositeEffect
{
    /// <summary>Applies the configured chain in place: colour grade, then box blur, then vignette.</summary>
    /// <param name="image">Frame to process.</param>
    /// <param name="parameters">Chain parameters.</param>
    /// <param name="blurScratch">Intermediate buffer of at least width*height*4 bytes.</param>
    public static void ApplyChainInPlace(RgbaImage image, CompositeChainParameters parameters, byte[] blurScratch)
    {
        ColorGradeEffect.ApplyInPlace(image, parameters.Grade);
        BoxBlurEffect.ApplyInPlace(image, parameters.BlurRadius, blurScratch);
        VignetteEffect.ApplyInPlace(image, parameters.VignetteStrength, parameters.VignetteStart);
    }
}
