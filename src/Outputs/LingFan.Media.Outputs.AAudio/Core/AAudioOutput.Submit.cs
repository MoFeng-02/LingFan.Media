using System.Buffers;

using LingFan.Media.Outputs.Shared.Pcm;

namespace LingFan.Media.Outputs.AAudio;

// 数据通路的提交分部：S16 校验、软件增益、阻塞写入与背压。
internal sealed unsafe partial class AAudioOutput
{
    /// <inheritdoc/>
    public void Submit(AudioFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_initialized || _stream == IntPtr.Zero)
            throw new InvalidOperationException("AAudio 输出尚未初始化，无法提交音频帧。");
        if (frame.Channels != _channels)
            throw new ArgumentException($"音频帧声道数 {frame.Channels} 与输出配置 {_channels} 不匹配。", nameof(frame));

        // 仅支持 S16（AAudio 流固定 PCM_I16；上游需保证一致，否则由宿主/管线转换）
        if (frame.SampleFormat != SampleFormat.S16)
            throw new NotSupportedException($"AAudio 输出仅支持 S16，收到 {frame.SampleFormat}。");

        int byteLength = frame.FrameCount * frame.Channels * 2; // S16
        if (frame.Data.Length < byteLength)
            throw new ArgumentException($"音频帧数据不足：期望 {byteLength} 字节，实际 {frame.Data.Length} 字节。", nameof(frame));

        ReadOnlySpan<byte> src = frame.Data.Span[..byteLength];

        if (_volume >= 0.999f)
        {
            WriteAll(src, frame.FrameCount);
            return;
        }

        // 软件增益：S16 样本缩放到租用缓冲（AAudio 无原生音量 API）
        byte[] rented = ArrayPool<byte>.Shared.Rent(byteLength);
        try
        {
            Span<byte> dst = rented.AsSpan(0, byteLength);
            src.CopyTo(dst);
            PcmGain.ApplyS16(dst, _volume);
            WriteAll(dst, frame.FrameCount);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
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
                int ret = AAudioStream_write(
                    _stream,
                    (IntPtr)(p + (long)framesWritten * bytesPerFrame),
                    totalFrames - framesWritten,
                    WriteTimeoutNanos);
                if (ret < 0)
                    throw new InvalidOperationException($"AAudioStream_write 失败，code={ret}。");
                if (ret == 0)
                    throw new TimeoutException("AAudioStream_write 超时（2 秒内未写入任何帧）。");
                framesWritten += ret;
            }
        }
    }
}
