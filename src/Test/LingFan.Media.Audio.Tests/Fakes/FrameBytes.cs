using System.Buffers.Binary;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Audio.Tests.Fakes;

/// <summary>
/// 按字节逐字段拼装 PCM 数据与音频帧。
/// </summary>
/// <remarks>
/// 这里只做「把已知数值写成小端字节」这种机械拼装，不复用被测的转换实现——
/// 若测试用被测代码自己编码再断言，编码和解码一起错时用例仍然绿，那就白测了。
/// </remarks>
internal static class FrameBytes
{
    /// <summary>把 float 采样写成小端 F32 字节。</summary>
    /// <param name="samples">float 采样。</param>
    /// <returns>PCM 字节。</returns>
    public static byte[] F32(params float[] samples)
    {
        var bytes = new byte[samples.Length * 4];
        for (int i = 0; i < samples.Length; i++)
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4, 4), samples[i]);
        return bytes;
    }

    /// <summary>把 short 采样写成小端 S16 字节。</summary>
    /// <param name="samples">short 采样。</param>
    /// <returns>PCM 字节。</returns>
    public static byte[] S16(params short[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2, 2), samples[i]);
        return bytes;
    }

    /// <summary>把 int 采样写成小端 S32 字节。</summary>
    /// <param name="samples">int 采样。</param>
    /// <returns>PCM 字节。</returns>
    public static byte[] S32(params int[] samples)
    {
        var bytes = new byte[samples.Length * 4];
        for (int i = 0; i < samples.Length; i++)
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * 4, 4), samples[i]);
        return bytes;
    }

    /// <summary>从 F32 字节读回 float 采样。</summary>
    /// <param name="pcm">PCM 字节。</param>
    /// <returns>float 采样。</returns>
    public static float[] ReadF32(ReadOnlySpan<byte> pcm)
    {
        var result = new float[pcm.Length / 4];
        for (int i = 0; i < result.Length; i++)
            result[i] = BinaryPrimitives.ReadSingleLittleEndian(pcm.Slice(i * 4, 4));
        return result;
    }

    /// <summary>从 S16 字节读回 short 采样。</summary>
    /// <param name="pcm">PCM 字节。</param>
    /// <returns>short 采样。</returns>
    public static short[] ReadS16(ReadOnlySpan<byte> pcm)
    {
        var result = new short[pcm.Length / 2];
        for (int i = 0; i < result.Length; i++)
            result[i] = BinaryPrimitives.ReadInt16LittleEndian(pcm.Slice(i * 2, 2));
        return result;
    }

    /// <summary>从 S32 字节读回 int 采样。</summary>
    /// <param name="pcm">PCM 字节。</param>
    /// <returns>int 采样。</returns>
    public static int[] ReadS32(ReadOnlySpan<byte> pcm)
    {
        var result = new int[pcm.Length / 4];
        for (int i = 0; i < result.Length; i++)
            result[i] = BinaryPrimitives.ReadInt32LittleEndian(pcm.Slice(i * 4, 4));
        return result;
    }

    /// <summary>以 F32 采样构造一帧，帧采样数按声道数换算。</summary>
    /// <param name="sampleRate">采样率（Hz）。</param>
    /// <param name="channels">声道数。</param>
    /// <param name="samples">交错采样。</param>
    /// <returns>音频帧。</returns>
    public static AudioFrame F32Frame(int sampleRate, int channels, params float[] samples) =>
        new(F32(samples), sampleRate, channels, SampleFormat.F32, TimeSpan.Zero,
            TimeSpan.FromMilliseconds(20), samples.Length / channels);

    /// <summary>以 S16 采样构造一帧，帧采样数按声道数换算。</summary>
    /// <param name="sampleRate">采样率（Hz）。</param>
    /// <param name="channels">声道数。</param>
    /// <param name="samples">交错采样。</param>
    /// <returns>音频帧。</returns>
    public static AudioFrame S16Frame(int sampleRate, int channels, params short[] samples) =>
        new(S16(samples), sampleRate, channels, SampleFormat.S16, TimeSpan.Zero,
            TimeSpan.FromMilliseconds(20), samples.Length / channels);

    /// <summary>以 S32 采样构造一帧，帧采样数按声道数换算。</summary>
    /// <param name="sampleRate">采样率（Hz）。</param>
    /// <param name="channels">声道数。</param>
    /// <param name="samples">交错采样。</param>
    /// <returns>音频帧。</returns>
    public static AudioFrame S32Frame(int sampleRate, int channels, params int[] samples) =>
        new(S32(samples), sampleRate, channels, SampleFormat.S32, TimeSpan.Zero,
            TimeSpan.FromMilliseconds(20), samples.Length / channels);
}
