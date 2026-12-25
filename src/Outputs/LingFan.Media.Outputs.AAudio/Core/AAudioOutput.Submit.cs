using System.Buffers;

using LingFan.Media.Outputs.Shared.Pcm;

namespace LingFan.Media.Outputs.AAudio;

// 数据通路的提交分部：首帧惰性初始化、采样率/声道校验、PCM 归一到 S16、软件增益、阻塞写入与背压。
internal sealed unsafe partial class AAudioOutput
{
    /// <inheritdoc/>
    public void Submit(AudioFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_paused) throw new OperationCanceledException("AAudio 输出已暂停或停止。");
        lock (_nativeGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // 惰性初始化（与 OpenAL/OHAudio 同契约）：FFmpeg/AAC 等场景 OpenAsync 时刻采样率未知
            // （OutputSampleRate=0，见 MediaPlayer.OpenAsync 的显式初始化守卫），首个真实帧携带
            // 采样率/声道数，在此按真实值打开流。
            if (_readyForInit && !_initialized)
            {
                if (frame.SampleRate <= 0 || frame.Channels <= 0)
                    throw new InvalidOperationException("AAudio 输出尚未初始化，且音频帧未携带有效采样率/声道数。");
                Initialize(frame.SampleRate, frame.Channels);
            }
            if (!_initialized || _stream == IntPtr.Zero)
                throw new InvalidOperationException("AAudio 输出尚未初始化，无法提交音频帧。");
            if (frame.Channels != _channels)
                throw new ArgumentException($"音频帧声道数 {frame.Channels} 与输出配置 {_channels} 不匹配。", nameof(frame));
            if (frame.SampleRate != _sampleRate)
                throw new ArgumentException($"音频帧采样率 {frame.SampleRate} 与输出配置 {_sampleRate} 不匹配。", nameof(frame));

            AnchorPlaybackClock(frame.Timestamp);
            // 流固定 PCM_I16：S16 直传；S32/F32 经 PcmS16 归一到 S16（租用缓冲，不接管帧所有权）。
            int byteLength = frame.FrameCount * frame.Channels * 2; // S16 目标字节数
            if (frame.SampleFormat == SampleFormat.S16)
            {
                if (frame.Data.Length < byteLength)
                    throw new ArgumentException($"音频帧数据不足：期望 {byteLength} 字节，实际 {frame.Data.Length} 字节。", nameof(frame));

                ReadOnlySpan<byte> src = frame.Data.Span[..byteLength];
                if (_volume >= 0.999f)
                {
                    WriteAll(src, frame.FrameCount);
                    return;
                }

                // 软件增益：S16 样本缩放到租用缓冲（AAudio 无原生音量 API）
                byte[] gainBuffer = ArrayPool<byte>.Shared.Rent(byteLength);
                try
                {
                    Span<byte> dst = gainBuffer.AsSpan(0, byteLength);
                    src.CopyTo(dst);
                    PcmGain.ApplyS16(dst, _volume);
                    WriteAll(dst, frame.FrameCount);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(gainBuffer);
                }
                return;
            }

            byte[] rented = ArrayPool<byte>.Shared.Rent(byteLength);
            try
            {
                Span<byte> dst = rented.AsSpan(0, byteLength);
                Span<short> samples = MemoryMarshal.Cast<byte, short>(dst);
                PcmS16.ConvertTo(frame.Data.Span, samples, frame.SampleFormat);
                if (_volume < 0.999f)
                    PcmGain.ApplyS16(dst, _volume);
                WriteAll(dst, frame.FrameCount);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }

        }
    }

    private void WriteAll(ReadOnlySpan<byte> pcm, int totalFrames)
    {
        int bytesPerFrame = _channels * 2; // S16
        int framesWritten = 0;
        fixed (byte* p = pcm)
        {
            while (framesWritten < totalFrames)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_paused) throw new OperationCanceledException("AAudio 输出已暂停或停止。");
                int ret = AAudioStream_write(
                    _stream,
                    (IntPtr)(p + (long)framesWritten * bytesPerFrame),
                    totalFrames - framesWritten,
                    WriteTimeoutNanos);
                if (ret < 0)
                    throw new InvalidOperationException($"AAudioStream_write 失败，code={ret}。");
                if (ret == 0) continue;
                framesWritten += ret;
            }
        }
    }

    private void AnchorPlaybackClock(TimeSpan timestamp)
    {
        lock (_clockGate)
        {
            if (_anchorMediaTicks == long.MinValue)
            {
                _anchorMediaTicks = timestamp.Ticks;
                _playbackFramesOrigin = AAudioStream_getFramesRead(_stream);
            }
        }
    }
}
