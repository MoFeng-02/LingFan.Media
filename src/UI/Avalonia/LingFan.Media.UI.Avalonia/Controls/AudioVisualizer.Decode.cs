using System;
using System.Buffers;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using LingFan.Media.Abstractions;

namespace LingFan.Media.UI.Avalonia;

// AudioVisualizer 的 PCM 解码与模拟波形段（DecodePcmToFloatMono/GenerateSimulatedWaveform）（部分类，由 AudioVisualizer.cs 按职责拆分，编译期等价）。
public sealed partial class AudioVisualizer
{
    /// <summary>
    /// 将交错 PCM 字节解码为单声道下混的 float 采样（控件内自实现，
    /// 因 Avalonia 层不引用 Audio 模块）。参考 Audio 模块的 PcmConversions 算法。
    /// </summary>
    private static void DecodePcmToFloatMono(ReadOnlySpan<byte> pcm, SampleFormat fmt, int channels, Span<float> dest)
    {
        if (channels <= 0) channels = 1;
        var avail = dest.Length;

        switch (fmt)
        {
            case SampleFormat.S16:
            {
                var s = MemoryMarshal.Cast<byte, short>(pcm);
                var frameCount = s.Length / channels;
                for (var i = 0; i < avail && i < frameCount; i++)
                {
                    long acc = 0;
                    for (var c = 0; c < channels; c++) acc += s[i * channels + c];
                    dest[i] = (acc / (float)channels) / 32768f;
                }
                break;
            }
            case SampleFormat.S32:
            {
                var s = MemoryMarshal.Cast<byte, int>(pcm);
                var frameCount = s.Length / channels;
                for (var i = 0; i < avail && i < frameCount; i++)
                {
                    long acc = 0;
                    for (var c = 0; c < channels; c++) acc += s[i * channels + c];
                    dest[i] = (acc / (float)channels) / 2147483648f;
                }
                break;
            }
            case SampleFormat.F32:
            {
                var s = MemoryMarshal.Cast<byte, float>(pcm);
                var frameCount = s.Length / channels;
                for (var i = 0; i < avail && i < frameCount; i++)
                {
                    var acc = 0f;
                    for (var c = 0; c < channels; c++) acc += s[i * channels + c];
                    dest[i] = acc / channels;
                }
                break;
            }
            default:
                // 未知格式：保持静音（dest 已清零）
                break;
        }
    }

    private float[] GenerateSimulatedWaveform(int count)
    {
        var data = new float[count];
        for (var i = 0; i < count; i++)
        {
            data[i] = (float)(_random.NextDouble() * 2 - 1) * 0.5f;
        }
        return data;
    }
}
