using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.FFmpeg.Audio;

namespace LingFan.Media.Backends.FFmpeg.Tests;

/// <summary>
/// 音频时间拉伸的采样格式转换纯计算测试。
/// </summary>
/// <remarks>
/// <para>交错零拷贝帧的源缓冲按 linesize 映射，可能含对齐填充，长度大于有效样本字节数；
/// 转换必须以目标缓冲的有效样本数为界，否则填充字节被当作样本写入会越界。
/// 这里直接驱动内部转换函数，不加载 FFmpeg 原生。</para>
/// <para>不测真解码/重采样节奏：那依赖真实解码器与设备，归探针。</para>
/// </remarks>
public sealed class AudioTimeStretchConversionTests
{
    /// <summary>S16 源含对齐填充时按目标有效样本数截取，不越界、不读入填充。</summary>
    [Fact]
    public void DecodeToFloat_S16_PaddedSource_TruncatesToValidSamples()
    {
        // 有效 2 样本（4 字节），源缓冲填充到 8 字节（模拟 linesize 对齐）。
        var pcm = new byte[8];
        BitConverter.TryWriteBytes(pcm.AsSpan(0, 2), (short)16384);
        BitConverter.TryWriteBytes(pcm.AsSpan(2, 2), (short)-16384);
        BitConverter.TryWriteBytes(pcm.AsSpan(4, 2), short.MaxValue); // 填充
        BitConverter.TryWriteBytes(pcm.AsSpan(6, 2), short.MaxValue); // 填充
        var dest = new float[2];

        FFmpegAudioTimeStretch.DecodeToFloat(pcm, SampleFormat.S16, dest);

        dest[0].Should().BeApproximately(0.5f, 0.0001f);
        dest[1].Should().BeApproximately(-0.5f, 0.0001f);
    }

    /// <summary>S16 源恰好无填充时逐样本正确换算（满量程趋近 ±1）。</summary>
    [Fact]
    public void DecodeToFloat_S16_ExactSource_ConvertsCorrectly()
    {
        var pcm = new byte[4];
        BitConverter.TryWriteBytes(pcm.AsSpan(0, 2), short.MaxValue);
        BitConverter.TryWriteBytes(pcm.AsSpan(2, 2), short.MinValue);
        var dest = new float[2];

        FFmpegAudioTimeStretch.DecodeToFloat(pcm, SampleFormat.S16, dest);

        dest[0].Should().BeApproximately(32767f / 32768f, 0.0001f);
        dest[1].Should().BeApproximately(-1f, 0.0001f);
    }

    /// <summary>S32 源含对齐填充时同样按目标有效样本数截取，不越界。</summary>
    [Fact]
    public void DecodeToFloat_S32_PaddedSource_TruncatesToValidSamples()
    {
        var pcm = new byte[16];
        BitConverter.TryWriteBytes(pcm.AsSpan(0, 4), 1073741824);
        BitConverter.TryWriteBytes(pcm.AsSpan(4, 4), -1073741824);
        BitConverter.TryWriteBytes(pcm.AsSpan(8, 4), int.MaxValue);  // 填充
        BitConverter.TryWriteBytes(pcm.AsSpan(12, 4), int.MaxValue); // 填充
        var dest = new float[2];

        FFmpegAudioTimeStretch.DecodeToFloat(pcm, SampleFormat.S32, dest);

        dest[0].Should().BeApproximately(0.5f, 0.0001f);
        dest[1].Should().BeApproximately(-0.5f, 0.0001f);
    }

    /// <summary>S16 编码再解码往返，误差落在量化精度内。</summary>
    [Fact]
    public void EncodeFromFloat_S16_RoundTripsWithinQuantization()
    {
        var samples = new[] { 0f, 0.5f, -0.5f, 0.9f };
        var pcm = new byte[samples.Length * 2];

        FFmpegAudioTimeStretch.EncodeFromFloat(samples, SampleFormat.S16, pcm);
        var back = new float[samples.Length];
        FFmpegAudioTimeStretch.DecodeToFloat(pcm, SampleFormat.S16, back);

        for (int i = 0; i < samples.Length; i++)
            back[i].Should().BeApproximately(samples[i], 0.001f);
    }
}