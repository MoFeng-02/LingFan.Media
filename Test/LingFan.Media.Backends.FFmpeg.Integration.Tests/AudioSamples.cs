using System.Runtime.InteropServices;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Backends.FFmpeg.Integration.Tests;

/// <summary>解码后 PCM 的读取与信号分析辅助（测试侧独立实现，不复用生产代码）。</summary>
internal static class AudioSamples
{
    /// <summary>把一帧 PCM 归一化为 [-1, 1] 的交错 float 样本。</summary>
    /// <param name="frame">音频帧。</param>
    /// <returns>长度为 FrameCount * Channels 的交错样本。</returns>
    public static float[] ReadInterleaved(AudioFrame frame)
    {
        int sampleCount = frame.FrameCount * frame.Channels;
        int bytesPerSample = frame.SampleFormat switch
        {
            SampleFormat.F32 => 4,
            SampleFormat.S32 => 4,
            SampleFormat.S16 => 2,
            _ => throw new NotSupportedException($"未知采样格式 {frame.SampleFormat}。"),
        };
        int required = sampleCount * bytesPerSample;
        if (frame.Data.Length < required)
            throw new InvalidOperationException(
                $"音频帧数据不足：长度 {frame.Data.Length}，至少需要 {required}（{frame.FrameCount} 样本 x {frame.Channels} 声道）。");

        ReadOnlySpan<byte> data = frame.Data.Span[..required];
        var result = new float[sampleCount];
        switch (frame.SampleFormat)
        {
            case SampleFormat.F32:
                MemoryMarshal.Cast<byte, float>(data).CopyTo(result);
                break;
            case SampleFormat.S16:
                ReadOnlySpan<short> s16 = MemoryMarshal.Cast<byte, short>(data);
                for (int i = 0; i < sampleCount; i++)
                    result[i] = s16[i] / 32768f;
                break;
            case SampleFormat.S32:
                ReadOnlySpan<int> s32 = MemoryMarshal.Cast<byte, int>(data);
                for (int i = 0; i < sampleCount; i++)
                    result[i] = s32[i] / 2147483648f;
                break;
        }
        return result;
    }

    /// <summary>
    /// 检测单声道 PCM 中的蜂鸣起点：以固定窗口计算均方根，从静音越过阈值的窗口起点记为一次起音。
    /// </summary>
    /// <param name="mono">单声道样本（[-1, 1]）。</param>
    /// <param name="sampleRate">采样率（Hz）。</param>
    /// <param name="windowMilliseconds">分析窗口长度（毫秒）。</param>
    /// <param name="rmsThreshold">判定为有声的窗口 RMS 阈值。</param>
    /// <returns>各次起音对应的样本序号（窗口起点）。</returns>
    public static List<long> FindOnsetSampleIndices(
        ReadOnlySpan<float> mono, int sampleRate, double windowMilliseconds = 5.0, float rmsThreshold = 0.05f)
    {
        int window = Math.Max(1, (int)Math.Round(sampleRate * windowMilliseconds / 1000.0));
        var onsets = new List<long>();
        bool inTone = false;
        for (int start = 0; start + window <= mono.Length; start += window)
        {
            double sum = 0;
            for (int i = 0; i < window; i++)
            {
                float v = mono[start + i];
                sum += (double)v * v;
            }
            double rms = Math.Sqrt(sum / window);
            bool active = rms > rmsThreshold;
            if (active && !inTone)
                onsets.Add(start);
            inTone = active;
        }
        return onsets;
    }
}
