using System.Runtime.InteropServices;
using LingFan.Media.Backends.FFmpeg.Interop;
using LingFan.Media.Backends.FFmpeg.SafeHandles;

namespace LingFan.Media.Backends.FFmpeg.Decoders;

/// <summary>
/// 基于 FFmpeg libavcodec 的 <see cref="IAudioDecoder"/> 实现。
/// </summary>
/// <remarks>
/// <para><b>异步策略</b>（与 <see cref="FFmpegVideoDecoder"/> 一致）：</para>
/// <list type="bullet">
/// <item><see cref="InitializeAsync"/>：接口契约，返回 <c>Task.CompletedTask</c>（无 I/O）。</item>
/// <item><see cref="Initialize"/>：同步，avcodec_find_decoder + alloc + open。</item>
/// <item><see cref="DecodeAsync"/>：热路径异步，<c>ValueTask.FromResult</c> 同步完成。</item>
/// <item><see cref="FlushAsync"/>：热路径异步，同上。</item>
/// <item><see cref="Reset"/>：同步，avcodec_flush_buffers。</item>
/// </list>
/// <para><b>重采样</b>：当 AudioSettings 指定的目标采样率/声道数/采样格式
/// 与解码源不同时，在 Initialize 中创建 SwrContext 重采样上下文；
/// 解码帧经 swr_convert_frame 重采样为目标格式后再封装为 AudioFrame。
/// 若目标与源一致则不创建。重采样为纯原生同步操作，不引入异步。</para>
/// <para><b>内存安全</b>：PCM 数据通过独立 byte[] 拷贝（不引用 FFmpeg 内部帧内存），
/// AudioFrame 以 <see cref="ReadOnlyMemory{T}"/> 封装，消费方用
/// <c>MemoryMarshal.Cast&lt;byte, float&gt;</c> 零拷贝访问。</para>
/// </remarks>
internal sealed partial class FFmpegAudioDecoder : IAudioDecoder, IFramePoolAware<AudioFrame>
{
    private readonly ILogger<FFmpegAudioDecoder> _logger;
    private SafeAVCodecContextHandle? _codecContextHandle;
    private IFramePool<AudioFrame>? _framePool;
    private SafeSwrContextHandle? _swrContext;
    private IntPtr _extradataBuffer;          // ctx->extradata 原生缓冲（含 64B padding，av_malloc 分配），由 avcodec_free_context 释放

    // 流时间基：解码帧 pts 以「流 time_base」为单位。demuxer 透传，用于建立 ctx->pkt_timebase 并做时间戳换算。
    // 解码后 ctx->time_base 常为 0，直接换算会使音频帧时间戳全 0（主时钟 SyncTo(0) 钉死、pos 不前进）。
    private Rational _timeBase;
    private double _tbSeconds;
    private AVSampleFormat _targetSampleFormat;
    private int _targetSampleRate;
    private int _targetChannels;
    private bool _disposed;

    /// <summary>解码器实际输出采样率（源采样率，或重采样目标采样率）。</summary>
    /// <remarks>Initialize 内赋值；供 MediaPlayer 初始化 WASAPI 设备率。</remarks>
    public int OutputSampleRate { get; private set; }

    /// <summary>解码器实际输出声道数（源声道数，或重采样目标声道数）。</summary>
    public int OutputChannels { get; private set; }
    private bool _initialized;

    /// <summary>FFmpeg EAGAIN 错误码。统一经 FF.AVERROR(FF.EAGAIN) 计算，不散落硬编码。</summary>
    private static readonly int EAGAIN = FF.AVERROR(FF.EAGAIN);

    /// <summary>
    /// 初始化 <see cref="FFmpegAudioDecoder"/> 的新实例。
    /// </summary>
    public FFmpegAudioDecoder(ILogger<FFmpegAudioDecoder> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc/>
    public AudioCodec Codec { get; private set; } = AudioCodec.Unknown;

    /// <inheritdoc/>
    /// <remarks>接口契约：无 I/O，返回 <see cref="Task.CompletedTask"/>。</remarks>
    public Task InitializeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public unsafe void Initialize(AudioCodec codec, AudioSettings settings)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_initialized)
            throw new InvalidOperationException("音频解码器已初始化");

        Codec = codec;
        AVCodecID codecId = MapAudioCodecToFFmpeg(codec);

        AVCodec* avCodec = FF.avcodec_find_decoder(codecId);
        if (avCodec == null)
            throw new NotSupportedException($"FFmpeg 未找到音频解码器: {codec} (codec_id={codecId})");

        AVCodecContext* ctx = FF.avcodec_alloc_context3(avCodec);
        if (ctx == null)
            throw new InvalidOperationException("avcodec_alloc_context3 失败");

        // 建立流时间基：解码帧 pts 以流 time_base 为单位，须由调用方写入 ctx->pkt_timebase。
        // 解码后 ctx->time_base 常为 0，直接用其换算会使音频帧时间戳全 0（主时钟 SyncTo(0) 钉死、pos 不前进）。
        _timeBase = settings.TimeBase;
        _tbSeconds = _timeBase.ToDouble();
        if (_timeBase.Denominator > 0)
        {
            AVRational tb = ctx->pkt_timebase;
            tb.num = _timeBase.Numerator;
            tb.den = _timeBase.Denominator;
            ctx->pkt_timebase = tb;
        }

        _codecContextHandle = new SafeAVCodecContextHandle((IntPtr)ctx);

        // 应用编解码器私有配置（extradata）：AAC 在 MP4 中为裸流，需 AudioSpecificConfig 才能解码，
        // 否则 avcodec_send_packet 返回 Invalid data。
        ApplyCodecConfiguration(ctx, settings.CodecConfiguration);

        // PCM 等裸采样编码器无法从码流推断采样率/声道布局，avcodec_open2 要求上下文已填好；
        // 轨道解析给出的源参数在此补全缺失项（已有值时保留编码器默认，不覆盖）。
        if (ctx->sample_rate == 0 && settings.SourceSampleRate is > 0)
            ctx->sample_rate = settings.SourceSampleRate.Value;
        if (ctx->ch_layout.nb_channels == 0 && settings.SourceChannels is > 0)
            FF.av_channel_layout_default(&ctx->ch_layout, settings.SourceChannels.Value);

        int ret = FF.avcodec_open2(ctx, avCodec, null);
        if (ret < 0)
        {
            _codecContextHandle.Dispose();
            _codecContextHandle = null;
            throw new InvalidOperationException($"avcodec_open2 失败: {GetErrorString(ret)} (code={ret})");
        }

        // 若目标采样率/声道数/采样格式与源不同，创建 SwrContext 重采样上下文。
        // 纯原生同步操作（swr_alloc_set_opts2 + swr_init），保持 Initialize 为 sync void，不引入异步。
        _targetSampleRate = settings.OutputSampleRate ?? ctx->sample_rate;
        _targetChannels = settings.OutputChannels ?? ctx->ch_layout.nb_channels;
        _targetSampleFormat = settings.OutputSampleFormat.HasValue
            ? MapTargetSampleFormat(settings.OutputSampleFormat.Value)
            : ctx->sample_fmt;

        // 输出率/声道数回写（供 MediaPlayer 初始化 WASAPI 设备率，确保与帧率一致）。
        OutputSampleRate = _targetSampleRate;
        OutputChannels = _targetChannels;

        bool needResample = _targetSampleFormat != ctx->sample_fmt
                            || _targetSampleRate != ctx->sample_rate
                            || _targetChannels != ctx->ch_layout.nb_channels;
        if (needResample)
        {
            CreateResampler(ctx);
        }

        _initialized = true;
        _logger.LogInformation("音频解码器初始化: {Codec}, {Rate}Hz/{Ch}ch/{Fmt}（重采样={Resample}）",
            codec, ctx->sample_rate, ctx->ch_layout.nb_channels, ctx->sample_fmt, _swrContext != null);
    }

    /// <summary>按已确定的目标参数与源上下文创建重采样上下文（Initialize 与 Reset 共用）。</summary>
    /// <param name="ctx">已打开的解码器上下文（提供源采样参数）。</param>
    /// <remarks>纯原生同步操作（swr_alloc_set_opts2 + swr_init）。新建上下文的内部延迟线为空。</remarks>
    private unsafe void CreateResampler(AVCodecContext* ctx)
    {
        AVChannelLayout outLayout;
        FF.av_channel_layout_default(&outLayout, _targetChannels);

        SwrContext* swr = null;
        SwrContext** pSwr = &swr;
        int sret = FF.swr_alloc_set_opts2(
            pSwr,
            &outLayout, _targetSampleFormat, _targetSampleRate,
            &ctx->ch_layout, ctx->sample_fmt, ctx->sample_rate,
            0, (void*)null);
        if (sret < 0)
        {
            throw new InvalidOperationException($"swr_alloc_set_opts2 失败: {GetErrorString(sret)} (code={sret})");
        }
        sret = FF.swr_init(swr);
        if (sret < 0)
        {
            var bad = new SafeSwrContextHandle((IntPtr)swr);
            bad.Dispose();
            throw new InvalidOperationException($"swr_init 失败: {GetErrorString(sret)} (code={sret})");
        }
        _swrContext = new SafeSwrContextHandle((IntPtr)swr);
    }
}
