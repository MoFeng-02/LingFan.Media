using LingFan.Media.Abstractions;

namespace LingFan.Media.Backends.MediaFoundation.Tests;

/// <summary>MediaFoundation 集成测试的环境辅助：定位入库 CC0 样本。</summary>
internal static class MfTestEnvironment
{
    /// <summary>入库 CC0 样本所在目录（构建时复制到输出目录）。</summary>
    public static string AssetsDirectory => Path.Combine(AppContext.BaseDirectory, "Assets");

    /// <summary>取入库样本的绝对路径；文件缺席直接失败。</summary>
    /// <param name="fileName">样本文件名（不含目录）。</param>
    /// <returns>样本绝对路径。</returns>
    public static string AssetPath(string fileName)
    {
        string path = Path.Combine(AssetsDirectory, fileName);
        if (!File.Exists(path))
            throw new FileNotFoundException($"入库测试样本缺失：{fileName}", path);
        return path;
    }

    /// <summary>把一帧解码音频的 PCM 归一化为 [-1, 1] 的交错 float 样本。</summary>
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
                System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(data).CopyTo(result);
                break;
            case SampleFormat.S16:
                ReadOnlySpan<short> s16 = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(data);
                for (int i = 0; i < sampleCount; i++)
                    result[i] = s16[i] / 32768f;
                break;
            case SampleFormat.S32:
                ReadOnlySpan<int> s32 = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, int>(data);
                for (int i = 0; i < sampleCount; i++)
                    result[i] = s32[i] / 2147483648f;
                break;
        }
        return result;
    }
}
