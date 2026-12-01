using System.Runtime.InteropServices;
using Android.Media;
using Java.Nio;
using AndroidMediaCodec = Android.Media.MediaCodec;

namespace LingFan.Media.Backends.MediaCodec.Decoders;

// AndroidAudioDecoder 的 参数解析与帧提取（TryParseAacOutputFormat/ExtractFrame/EnsureInitialized） 职责段（部分类，由 AndroidAudioDecoder.cs 按职责拆分，编译期等价）。
// 字段/ctor/Initialize 在主文件。
internal sealed partial class AndroidAudioDecoder
{
    /// <summary>
    /// 从 AAC AudioSpecificConfig（csd-0）前 13 位推断 HE-AAC（SBR/PS）的真实输出采样率/声道数。
    /// 仅处理 audioObjectType=5（SBR，采样率x2）与 29（SBR+PS，采样率x2 且上混立体声）；
    /// 逃逸对象类型（31）、显式/逃逸采样率、PCE 声道配置（0）等罕见情况保守返回 false（不纠正）。
    /// </summary>
    private static bool TryParseAacOutputFormat(ReadOnlyMemory<byte> csd, out int sampleRate, out int channels)
    {
        sampleRate = 0;
        channels = 0;
        var s = csd.Span;
        if (s.Length < 2) return false;

        // AudioSpecificConfig 位布局（MSB 优先）：
        //   audioObjectType(5) | samplingFrequencyIndex(4) | channelConfiguration(4) | …
        int audioObjectType = s[0] >> 3;
        if (audioObjectType == 31) return false; // 逃逸对象类型：罕见，保守放弃
        int freqIndex = ((s[0] & 0x07) << 1) | (s[1] >> 7);
        int channelConfig = (s[1] >> 3) & 0x0F;

        int coreRate = freqIndex switch
        {
            0 => 96000, 1 => 88200, 2 => 64000, 3 => 48000, 4 => 44100, 5 => 32000,
            6 => 24000, 7 => 22050, 8 => 16000, 9 => 12000, 10 => 11025, 11 => 8000,
            12 => 7350, _ => 0, // 13/14 显式频率、15 逃逸：保守放弃
        };
        if (coreRate <= 0) return false;

        bool sbr = audioObjectType is 5 or 29;
        if (!sbr) return false; // 非 HE-AAC：无需纠正

        sampleRate = coreRate * 2;
        // SBR+PS(29) 上混为立体声；纯 SBR(5) 保持核心声道数（0=PCE 在带内，保守放弃）。
        channels = audioObjectType == 29
            ? 2
            : channelConfig switch { 1 => 1, 2 => 2, 3 => 3, 4 => 4, 5 => 5, 6 => 6, 7 => 8, _ => 0 };
        if (channels <= 0) return false;
        return true;
    }

    private AudioFrame ExtractFrame(int idx, AndroidMediaCodec.BufferInfo info)
    {
        var buf = _codec!.GetOutputBuffer(idx);
        if (buf is null)
            throw new InvalidOperationException("[ANDROID-AUD] getOutputBuffer 返回 null");

        int validBytes = info.Size <= 0 ? 0 : info.Size;
        var pcm = new byte[validBytes];
        if (validBytes > 0)
        {
            // getOutputBuffer 返回的 buffer position 指向数据起点（info.Offset）；Get 拷贝 Remaining 字节。
            buf.Position(info.Offset);
            buf.Get(pcm);
        }

        int bps = AndroidCodecMaps.BytesPerSample(_sampleFormat);
        int frameCount = bps > 0 && _outputChannels > 0
            ? validBytes / (bps * _outputChannels)
            : 0;

        var ts = info.PresentationTimeUs >= 0
            ? TimeSpan.FromTicks(info.PresentationTimeUs * 10)
            : TimeSpan.Zero;

        return new AudioFrame(pcm, _outputSampleRate, _outputChannels, _sampleFormat, ts, TimeSpan.Zero, frameCount);
    }

    private void EnsureInitialized()
    {
        if (!_initialized || _codec is null)
            throw new InvalidOperationException("AndroidAudioDecoder 尚未 Initialize。");
    }
}
