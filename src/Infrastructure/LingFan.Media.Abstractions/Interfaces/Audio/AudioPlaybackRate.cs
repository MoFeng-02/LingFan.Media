namespace LingFan.Media.Abstractions;

/// <summary>播放与时间拉伸共同支持的倍速范围。</summary>
public static class AudioPlaybackRate
{
    /// <summary>最小倍速。</summary>
    public const float Minimum = 0.25f;

    /// <summary>最大倍速。</summary>
    public const float Maximum = 16f;

    /// <summary>判断倍速是否为当前实现支持的有限正值。</summary>
    /// <param name="value">待校验的倍速。</param>
    /// <returns>倍速位于支持范围内时为 true。</returns>
    public static bool IsSupported(float value)
        => float.IsFinite(value) && value >= Minimum && value <= Maximum;
}
