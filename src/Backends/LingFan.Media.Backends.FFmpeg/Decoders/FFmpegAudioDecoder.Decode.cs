using System.Runtime.InteropServices;
using LingFan.Media.Backends.FFmpeg.Interop;
using LingFan.Media.Backends.FFmpeg.SafeHandles;

namespace LingFan.Media.Backends.FFmpeg.Decoders;

// FFmpegAudioDecoder 的 解码段（ApplyCodecConfiguration/DecodeAsync/DecodeCore/FlushAsync/FlushCore），部分类，由 FFmpegAudioDecoder.cs 按职责拆分，编译期等价。
internal sealed partial class FFmpegAudioDecoder : IAudioDecoder, IFramePoolAware<AudioFrame>
{
    /// <summary>
    /// 将编解码器私有配置写入 <c>ctx->extradata</c>（含 64 字节零填充，符合 ffmpeg 要求）。
    /// </summary>
    /// <remarks>
    /// <para>缓冲必须用 <c>av_malloc</c> 分配：<c>avcodec_free_context</c> 经
    /// <c>av_freep(&amp;avctx->extradata)</c> 释放，须与分配器匹配（与视频解码器同款修正——
    /// <see cref="Marshal.AllocHGlobal(nint)"/> 组合会在退出时双重释放 + 分配器错配 -> 原生访问违例）。</para>
    /// </remarks>
    private unsafe void ApplyCodecConfiguration(AVCodecContext* ctx, ReadOnlyMemory<byte> cfg)
    {
        int size = cfg.Length;
        if (size <= 0)
            return;
        int padded = size + 64;
        byte* buf = (byte*)FF.av_malloc((UIntPtr)padded);
        if (buf == null)
            return;
        cfg.Span.CopyTo(new Span<byte>(buf, size));
        new Span<byte>(buf + size, 64).Clear();
        _extradataBuffer = (IntPtr)buf;
        ctx->extradata = buf;
        ctx->extradata_size = size;
    }

    /// <inheritdoc/>
    /// <remarks>热路径异步：CPU 密集型同步操作，<see cref="ValueTask.FromResult{TResult}"/> 同步完成。</remarks>
    public unsafe ValueTask<AudioFrame?> DecodeAsync(MediaPacket packet)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_initialized)
            throw new InvalidOperationException("音频解码器尚未初始化");

        AudioFrame? frame = DecodeCore(packet);
        return ValueTask.FromResult(frame);
    }

    /// <summary>DecodeAsync 的核心逻辑。</summary>
    private unsafe AudioFrame? DecodeCore(MediaPacket packet)
    {
        AVCodecContext* ctx = (AVCodecContext*)_codecContextHandle!.DangerousGetHandle();

        AVPacket* pkt = FF.av_packet_alloc();
        if (pkt == null)
            throw new InvalidOperationException("av_packet_alloc 失败");

        try
        {
            // 使用 av_new_packet 分配（含 AV_INPUT_BUFFER_PADDING_SIZE 填充）
            int allocRet = FF.av_new_packet(pkt, packet.Data.Length);
            if (allocRet < 0)
                throw new InvalidOperationException($"av_new_packet 失败: {GetErrorString(allocRet)} (code={allocRet})");
            packet.Data.Span.CopyTo(new Span<byte>(pkt->data, packet.Data.Length));
            // 防御 time_base.num==0 导致 av_q2d 返回 0 -> 除以零产生 Infinity/NaN
            double timeBase = _tbSeconds;
            pkt->pts = timeBase > 0
                ? (long)(packet.Timestamp.TotalSeconds / timeBase)
                : FF.AV_NOPTS_VALUE;

            int ret = FF.avcodec_send_packet(ctx, pkt);
            if (ret < 0 && ret != EAGAIN)
            {
                if (ret != FF.AVERROR_EOF)
                    _logger.LogWarning("avcodec_send_packet 返回 {Ret}: {Error}", ret, GetErrorString(ret));
                return null;
            }

            AVFrame* avFrame = FF.av_frame_alloc();
            if (avFrame == null)
                throw new InvalidOperationException("av_frame_alloc 失败");
            try
            {
                ret = FF.avcodec_receive_frame(ctx, avFrame);
                if (ret == EAGAIN || ret == FF.AVERROR_EOF)
                    return null;
                if (ret < 0)
                {
                    _logger.LogWarning("avcodec_receive_frame 返回 {Ret}: {Error}", ret, GetErrorString(ret));
                    return null;
                }

                return ReceiveToAudioFrame(avFrame, ctx);
            }
            finally
            {
                AVFrame* p = avFrame;
                FF.av_frame_free(&p);
            }
        }
        finally
        {
            // av_packet_unref 释放 av_new_packet 分配的内部缓冲（通过 pkt->buf 引用计数）
            FF.av_packet_unref(pkt);
            AVPacket* p = pkt;
            FF.av_packet_free(&p);
        }
    }

    /// <inheritdoc/>
    public unsafe ValueTask<AudioFrame?> FlushAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_initialized)
            throw new InvalidOperationException("音频解码器尚未初始化");

        AudioFrame? frame = FlushCore();
        return ValueTask.FromResult(frame);
    }

    /// <summary>FlushAsync 的核心逻辑。</summary>
    private unsafe AudioFrame? FlushCore()
    {
        AVCodecContext* ctx = (AVCodecContext*)_codecContextHandle!.DangerousGetHandle();

        int ret = FF.avcodec_send_packet(ctx, null);
        if (ret < 0)
            return null;

        AVFrame* avFrame = FF.av_frame_alloc();
        if (avFrame == null)
            throw new InvalidOperationException("av_frame_alloc 失败");
        try
        {
            ret = FF.avcodec_receive_frame(ctx, avFrame);
            if (ret < 0)
                return null;
            return ReceiveToAudioFrame(avFrame, ctx);
        }
        finally
        {
            AVFrame* p = avFrame;
            FF.av_frame_free(&p);
        }
    }
}
