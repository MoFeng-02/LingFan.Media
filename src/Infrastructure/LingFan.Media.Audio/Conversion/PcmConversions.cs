namespace LingFan.Media.Audio;

using System;
using System.Runtime.InteropServices;
using LingFan.Media.Abstractions;

/// <summary>
/// PCM 字节与 float[-1,1] 采样互转（Audio 程序集内共享，AOT 友好、无反射）。
/// 供效果器（Equalizer/Reverb/Compressor）与 MixerChannel 复用，避免重复实现。
/// </summary>
internal static class PcmConversions
{
    public static int BytesPerSample(SampleFormat fmt) => fmt switch
    {
        SampleFormat.S16 => 2,
        SampleFormat.S32 => 4,
        SampleFormat.F32 => 4,
        _ => 4,
    };

    /// <summary>将 PCM 字节解码为 float 采样（范围约 [-1, 1]）。</summary>
    /// <param name="pcm">对齐的 PCM 字节（长度 = sampleCount * BytesPerSample）。</param>
    /// <param name="fmt">采样格式。</param>
    /// <param name="dest">输出 float 缓冲（长度不小于 sampleCount）。</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="pcm"/> 长度不是格式宽度的整数倍，或 <paramref name="dest"/> 短于采样数。
    /// </exception>
    /// <remarks>
    /// 长度不符在入口显式拒绝：热路径里靠 <see cref="MemoryMarshal.Cast{TFrom, TTo}(ReadOnlySpan{TFrom})"/>
    /// 与逐个索引写出触发的越界异常，抛出的类型随分支而变（索引越界与参数越界混杂），
    /// 现场只能看到一个与调用点无关的堆栈。统一在这里报出「哪一侧有多长」更容易定位。
    /// </remarks>
    public static void DecodeToFloat(ReadOnlySpan<byte> pcm, SampleFormat fmt, Span<float> dest)
    {
        int bps = BytesPerSample(fmt);
        if (pcm.Length % bps != 0)
            throw new ArgumentException($"PCM 字节长度 {pcm.Length} 不是采样宽度 {bps} 的整数倍。", nameof(pcm));

        int count = pcm.Length / bps;
        if (dest.Length < count)
            throw new ArgumentException($"目的缓冲长度 {dest.Length} 短于采样数 {count}（{fmt}）。", nameof(dest));

        switch (fmt)
        {
            case SampleFormat.S16:
            {
                var s = MemoryMarshal.Cast<byte, short>(pcm);
                for (int i = 0; i < count; i++) dest[i] = s[i] / 32768f;
                break;
            }
            case SampleFormat.S32:
            {
                var s = MemoryMarshal.Cast<byte, int>(pcm);
                for (int i = 0; i < count; i++) dest[i] = s[i] / 2147483648f;
                break;
            }
            case SampleFormat.F32:
                MemoryMarshal.Cast<byte, float>(pcm)[..count].CopyTo(dest);
                break;
            default:
                MemoryMarshal.Cast<byte, float>(pcm)[..count].CopyTo(dest);
                break;
        }
    }

    /// <summary>将 float 采样编码为 PCM 字节（clamp 到格式范围）。</summary>
    /// <param name="samples">float 采样（范围约 [-1, 1]）。</param>
    /// <param name="fmt">目标采样格式。</param>
    /// <param name="dest">输出 PCM 字节（长度不小于 samples.Length * BytesPerSample）。</param>
    /// <exception cref="ArgumentException">输出缓冲短于所需字节数。</exception>
    /// <remarks>长度校验与 <see cref="DecodeToFloat"/> 对称，理由见该方法的 remarks。</remarks>
    public static void EncodeFromFloat(ReadOnlySpan<float> samples, SampleFormat fmt, Span<byte> dest)
    {
        int bps = BytesPerSample(fmt);
        int needed = samples.Length * bps;
        if (dest.Length < needed)
            throw new ArgumentException($"目的缓冲长度 {dest.Length} 短于所需 {needed} 字节（{fmt}）。", nameof(dest));

        switch (fmt)
        {
            case SampleFormat.S16:
            {
                var d = MemoryMarshal.Cast<byte, short>(dest);
                for (int i = 0; i < samples.Length; i++)
                    d[i] = (short)Math.Clamp(samples[i] * 32767f, short.MinValue, short.MaxValue);
                break;
            }
            case SampleFormat.S32:
            {
                var d = MemoryMarshal.Cast<byte, int>(dest);
                for (int i = 0; i < samples.Length; i++)
                {
                    if (samples[i] >= 1f) d[i] = int.MaxValue;
                    else if (samples[i] <= -1f) d[i] = int.MinValue;
                    else d[i] = (int)(samples[i] * 2147483647f);
                }
                break;
            }
            case SampleFormat.F32:
                samples.CopyTo(MemoryMarshal.Cast<byte, float>(dest));
                break;
            default:
                samples.CopyTo(MemoryMarshal.Cast<byte, float>(dest));
                break;
        }
    }
}
