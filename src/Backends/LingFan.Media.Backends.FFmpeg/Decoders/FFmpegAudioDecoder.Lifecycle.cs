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
        // 重采样器有内部延迟线（滤波历史）：仅 flush 解码器会让定位前的旧采样残留进定位后的首批输出。
        // 重建 SwrContext 清空延迟线；目标参数不变，源参数仍取自已打开的上下文。
        if (_swrContext != null)
        {
            _swrContext.Dispose();
            _swrContext = null;
            CreateResampler(ctx);
        }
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

    internal static AVSampleFormat MapTargetSampleFormat(SampleFormat fmt) => fmt switch
    {
        SampleFormat.S16 => AVSampleFormat.AV_SAMPLE_FMT_S16,
        SampleFormat.S32 => AVSampleFormat.AV_SAMPLE_FMT_S32,
        SampleFormat.F32 => AVSampleFormat.AV_SAMPLE_FMT_FLT,
        _ => throw new NotSupportedException($"不支持的音频采样格式: {fmt}")
    };

    private static AVCodecID MapAudioCodecToFFmpeg(AudioCodec codec) => codec switch
    {
        AudioCodec.AAC => FFmpegCodecIds.AAC,
        AudioCodec.MP3 => FFmpegCodecIds.MP3,
        AudioCodec.Opus => FFmpegCodecIds.Opus,
        AudioCodec.FLAC => FFmpegCodecIds.FLAC,
        AudioCodec.Vorbis => FFmpegCodecIds.Vorbis,
        AudioCodec.PCM => FFmpegCodecIds.PcmS16LE,
        AudioCodec.AC3 => FFmpegCodecIds.AC3,
        _ => throw new NotSupportedException($"不支持的音频编解码器: {codec}")
    };

    /// <summary>把 FFmpeg 采样格式映射为中立采样格式；无法表示时抛 <see cref="NotSupportedException"/>。</summary>
    /// <remarks>
    /// 不得把未知格式默认标为 S16：帧构建按原生格式的真实每样本字节数拷贝，
    /// 错误打标会让下游按 16 位整数解释 8/64 位或双精度 PCM，产生噪声或提交失败。
    /// </remarks>
    internal static SampleFormat MapSampleFormatFromFFmpeg(AVSampleFormat fmt) => fmt switch
    {
        AVSampleFormat.AV_SAMPLE_FMT_S16 => SampleFormat.S16,
        AVSampleFormat.AV_SAMPLE_FMT_S16P => SampleFormat.S16,
        AVSampleFormat.AV_SAMPLE_FMT_S32 => SampleFormat.S32,
        AVSampleFormat.AV_SAMPLE_FMT_S32P => SampleFormat.S32,
        AVSampleFormat.AV_SAMPLE_FMT_FLT => SampleFormat.F32,
        AVSampleFormat.AV_SAMPLE_FMT_FLTP => SampleFormat.F32,
        _ => throw new NotSupportedException($"不支持的音频采样格式: {fmt}。")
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
