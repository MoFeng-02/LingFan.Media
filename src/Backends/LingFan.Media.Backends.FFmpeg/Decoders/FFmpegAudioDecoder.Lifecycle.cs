using System.Runtime.InteropServices;
using LingFan.Media.Backends.FFmpeg.Interop;
using LingFan.Media.Backends.FFmpeg.SafeHandles;

namespace LingFan.Media.Backends.FFmpeg.Decoders;

// FFmpegAudioDecoder 的 生命周期段（SetFramePool/Reset/Dispose/DisposeAsync/格式映射），部分类，由 FFmpegAudioDecoder.cs 按职责拆分，编译期等价。
internal sealed partial class FFmpegAudioDecoder : IAudioDecoder, IFramePoolAware<AudioFrame>
{
    /// <inheritdoc/>
    public void SetFramePool(IFramePool<AudioFrame>? pool)
    {
        _framePool = pool;
    }

    /// <inheritdoc/>
    public unsafe void Reset()
    {
        if (!_initialized || _codecContextHandle == null) return;
        AVCodecContext* ctx = (AVCodecContext*)_codecContextHandle.DangerousGetHandle();
        FF.avcodec_flush_buffers(ctx);
        _logger.LogDebug("音频解码器已重置");
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _swrContext?.Dispose();
        _swrContext = null;
        // extradata 由 av_malloc 分配并挂入 ctx->extradata，avcodec_free_context 的
        // av_freep(&avctx->extradata) 会释放——此处仅清引用，绝不可再释放（双重释放 -> 退出 AV）。
        _extradataBuffer = IntPtr.Zero;
        _codecContextHandle?.Dispose();
        _codecContextHandle = null;
        _initialized = false;
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    // 辅助方法

    private static AVSampleFormat MapTargetSampleFormat(SampleFormat fmt) => fmt switch
    {
        SampleFormat.S16 => AVSampleFormat.AV_SAMPLE_FMT_S16,
        SampleFormat.S32 => AVSampleFormat.AV_SAMPLE_FMT_S32,
        SampleFormat.F32 => AVSampleFormat.AV_SAMPLE_FMT_FLT,
        _ => AVSampleFormat.AV_SAMPLE_FMT_S16
    };

    private static AVCodecID MapAudioCodecToFFmpeg(AudioCodec codec) => codec switch
    {
        AudioCodec.AAC => AVCodecID.AV_CODEC_ID_AAC,
        AudioCodec.MP3 => AVCodecID.AV_CODEC_ID_MP3,
        AudioCodec.Opus => AVCodecID.AV_CODEC_ID_OPUS,
        AudioCodec.FLAC => AVCodecID.AV_CODEC_ID_FLAC,
        AudioCodec.Vorbis => AVCodecID.AV_CODEC_ID_VORBIS,
        AudioCodec.PCM => AVCodecID.AV_CODEC_ID_PCM_S16LE,
        AudioCodec.AC3 => AVCodecID.AV_CODEC_ID_AC3,
        _ => throw new NotSupportedException($"不支持的音频编解码器: {codec}")
    };

    private static SampleFormat MapSampleFormatFromFFmpeg(AVSampleFormat fmt) => fmt switch
    {
        AVSampleFormat.AV_SAMPLE_FMT_S16 => SampleFormat.S16,
        AVSampleFormat.AV_SAMPLE_FMT_S16P => SampleFormat.S16,
        AVSampleFormat.AV_SAMPLE_FMT_S32 => SampleFormat.S32,
        AVSampleFormat.AV_SAMPLE_FMT_S32P => SampleFormat.S32,
        AVSampleFormat.AV_SAMPLE_FMT_FLT => SampleFormat.F32,
        AVSampleFormat.AV_SAMPLE_FMT_FLTP => SampleFormat.F32,
        _ => SampleFormat.S16
    };

    private static string GetErrorString(int errorCode)
    {
        unsafe
        {
            byte* buf = stackalloc byte[FF.AV_ERROR_MAX_STRING_SIZE];
            FF.av_strerror(errorCode, buf, (UIntPtr)FF.AV_ERROR_MAX_STRING_SIZE);
            return Marshal.PtrToStringUTF8((IntPtr)buf) ?? $"error code {errorCode}";
        }
    }
}
