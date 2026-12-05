namespace LingFan.Media.Outputs.Shared.Pcm;

/// <summary>
/// PCM 到交错 S16 的归一转换（仅接受 S16 的输出后端共用：OpenAL core 通用格式）。
/// </summary>
/// <remarks>
/// 纯 CPU 计算，同步、无分配。S32 取高 16 位（截断）；F32 乘 32768 后饱和；
/// 与 Audio 模块的 float 互转（PcmConversions）口径不同，本类只服务 S16 目标设备。
/// </remarks>
public static class PcmS16
{
    /// <summary>将 S16/S32/F32 PCM 归一到交错 S16。</summary>
    /// <param name="src">源 PCM 字节（交错，长度须为源格式采样宽度的整数倍）。</param>
    /// <param name="dst">目标 S16 采样缓冲（容量须不小于源采样数）。</param>
    /// <param name="format">源采样格式（S16/S32/F32）。</param>
    /// <exception cref="NotSupportedException">其余格式不支持。</exception>
    public static void ConvertTo(ReadOnlySpan<byte> src, Span<short> dst, SampleFormat format)
    {
        switch (format)
        {
            case SampleFormat.S16:
                MemoryMarshal.Cast<byte, short>(src).CopyTo(dst);
                break;
            case SampleFormat.S32:
                var s32 = MemoryMarshal.Cast<byte, int>(src);
                for (int i = 0; i < dst.Length; i++)
                    dst[i] = (short)(s32[i] >> 16);
                break;
            case SampleFormat.F32:
                var f32 = MemoryMarshal.Cast<byte, float>(src);
                for (int i = 0; i < dst.Length; i++)
                    dst[i] = (short)Math.Clamp(f32[i] * 32768f, -32768f, 32767f);
                break;
            default:
                throw new NotSupportedException($"不支持的采样格式：{format}");
        }
    }
}