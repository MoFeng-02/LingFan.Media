namespace LingFan.Media.Outputs.Shared.Pcm;

/// <summary>
/// S16 PCM 软件增益（无原生音量 API 的输出后端共用：AAudio / Apple AudioUnit）。
/// </summary>
/// <remarks>
/// 纯 CPU 计算，同步、无分配；调用方在写入设备/环形缓冲前应用。
/// </remarks>
public static class PcmGain
{
    /// <summary>对 S16 交错 PCM 应用线性增益（就地缩放，饱和到 short 范围）。</summary>
    /// <param name="pcm">交错 S16 PCM 字节（长度为 2 的整数倍）。</param>
    /// <param name="gain">线性增益（0=静音，1=原样）。</param>
    public static void ApplyS16(Span<byte> pcm, float gain)
    {
        Span<short> samples = MemoryMarshal.Cast<byte, short>(pcm);
        for (int i = 0; i < samples.Length; i++)
            samples[i] = (short)Math.Clamp((int)(samples[i] * gain), short.MinValue, short.MaxValue);
    }
}