using LingFan.Media.Backends.OpenHarmony.Interop;

namespace LingFan.Media.Backends.OpenHarmony.Decoders;

/// <summary>
/// 基于 OH_AudioCodec（isEncoder=false）的音频解码器（Buffer 模式 + 同步查询，API 20+）。
/// 输出 PCM 拷贝为托管 AudioFrame。
/// </summary>
/// <remarks>
/// <para><b>异步策略</b>：DecodeAsync/FlushAsync 为热路径，内部同步原生调用，
/// 返回已完成 ValueTask；Initialize 为同步初始化。</para>
/// <para><b>输出参数时序</b>：OutputSampleRate/OutputChannels 在 Initialize 后允许为 0，
/// 首个音频帧产出前从输出描述回填（契约义务）。</para>
/// <para><b>仅 OpenHarmony 可用</b>：非 OHOS 运行时 Initialize 抛 <see cref="PlatformNotSupportedException"/>。</para>
/// </remarks>
internal sealed partial class OpenHarmonyAudioDecoder : IAudioDecoder
{
    private readonly OpenHarmonyBackend _backend;
    private readonly ILogger<OpenHarmonyAudioDecoder> _logger;

    private nint _codec;
    private AudioCodec _codecType = AudioCodec.Unknown;
    private AudioSettings _settings = null!;
    private bool _initialized;
    private bool _disposed;

    private readonly Queue<PendingPacket> _pendingInput = new();
    private readonly Queue<AudioFrame> _pendingFrames = new();
    private bool _eosQueued;
    private bool _eosOutputSeen;
    private bool _outputTerminated;

    private int _outputSampleRate;
    private int _outputChannels;
    private SampleFormat _outputSampleFormat = SampleFormat.S16;

    private int _packetsFed;
    private int _framesProduced;
    private int _inputQueryFailed;
    private int _outputQueryFailed;

    // 专用单线程调度器：OHOS 音频同步模式 Query/Push/Free 须钉在固定线程（跨线程池调用返回 InvalidVal）。
    private AudioCodecDispatcher? _dispatcher;

    // EOS 排空总超时兜底（与视频侧同口径）。
    private const int DrainTimeoutSeconds = 5;

    /// <summary>初始化 OpenHarmony 音频解码器的新实例。</summary>
    /// <param name="backend">后端入口。</param>
    /// <param name="logger">日志器。</param>
    public OpenHarmonyAudioDecoder(OpenHarmonyBackend backend, ILogger<OpenHarmonyAudioDecoder> logger)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc/>
    public AudioCodec Codec => _codecType;

    /// <inheritdoc/>
    public int OutputSampleRate => _outputSampleRate;

    /// <inheritdoc/>
    public int OutputChannels => _outputChannels;

    /// <inheritdoc/>
    public Task InitializeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public void Initialize(AudioCodec codec, AudioSettings settings)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_initialized)
            throw new InvalidOperationException("OpenHarmonyAudioDecoder 已初始化，不可重复初始化。");
        ArgumentNullException.ThrowIfNull(settings);
        OpenHarmonyRuntime.EnsureOpenHarmony();

        string mime = OpenHarmonyCodecMaps.AudioCodecToMime(codec)
            ?? throw new NotSupportedException($"OpenHarmony 后端不支持音频编解码器 {codec}。");
        int rate = settings.SourceSampleRate ?? 0;
        int channels = settings.SourceChannels ?? 0;
        if (rate <= 0 || channels <= 0)
            throw new NotSupportedException("OpenHarmony 音频解码要求轨道提供采样率与声道数（Configure 必填）。");

        _codecType = codec;
        _settings = settings;

        // 全部原生调用钉在专用调度线程（OHOS 音频同步模式线程亲和）。
        _dispatcher = new AudioCodecDispatcher("ohos-aud-dec");
        _dispatcher.Invoke(() => InitializeCore(codec, settings, mime, rate, channels));

        _initialized = true;
        _logger.LogInformation("[OHOS-AUD] 初始化：{Codec} {Rate}Hz {Channels}ch", codec, rate, channels);
    }

    private void InitializeCore(AudioCodec codec, AudioSettings settings, string mime, int rate, int channels)
    {
        _codec = OhosAudioCodec.OH_AudioCodec_CreateByMime(mime, isEncoder: false);
        if (_codec == nint.Zero)
            throw new NotSupportedException($"OH_AudioCodec 创建失败（{mime}）。");

        // 官方同步模式示例用空格式 + 手动设键（不用 CreateAudioFormat，避免预置键冲突）。
        nint format = OhosMediaCore.OH_AVFormat_Create();
        if (format == nint.Zero)
        {
            OhosAudioCodec.OH_AudioCodec_Destroy(_codec);
            _codec = nint.Zero;
            throw new NotSupportedException("OH_AVFormat 音频格式创建失败。");
        }
        try
        {
            // 必选（官方示例口径）：采样格式、声道数、声道布局、采样率。
            OhosMediaCore.OH_AVFormat_SetIntValue(format, OhosMediaKeys.AudioSampleFormat, (int)OhosBitsPerSample.S16Le);
            OhosMediaCore.OH_AVFormat_SetIntValue(format, OhosMediaKeys.AudioChannelCount, channels);
            OhosMediaCore.OH_AVFormat_SetLongValue(format, OhosMediaKeys.ChannelLayout, ChannelLayoutFor(channels));
            OhosMediaCore.OH_AVFormat_SetIntValue(format, OhosMediaKeys.AudioSampleRate, rate);
            // 同步模式必须显式使能（官方契约：不配置默认异步，Query 系接口报 OperateNotPermit）。
            OhosMediaCore.OH_AVFormat_SetIntValue(format, OhosMediaKeys.EnableSyncMode, 1);
            if (!settings.CodecConfiguration.IsEmpty)
            {
                // 编解码器特定数据（AAC 的 AudioSpecificConfig），由解封装获取。
                OhosMediaCore.OH_AVFormat_SetBuffer(format, OhosMediaKeys.CodecConfig,
                    in settings.CodecConfiguration.Span[0], (nuint)settings.CodecConfiguration.Length);
            }

            var err = OhosAudioCodec.OH_AudioCodec_Configure(_codec, format);
            if (err == OhosAvErrCode.Ok) err = OhosAudioCodec.OH_AudioCodec_Prepare(_codec);
            if (err == OhosAvErrCode.Ok) err = OhosAudioCodec.OH_AudioCodec_Start(_codec);
            if (err != OhosAvErrCode.Ok)
            {
                OhosAudioCodec.OH_AudioCodec_Destroy(_codec);
                _codec = nint.Zero;
                throw new NotSupportedException($"OpenHarmony 音频解码器配置/启动失败：{err}（{mime} {rate}Hz {channels}ch）。");
            }
        }
        finally
        {
            OhosMediaCore.OH_AVFormat_Destroy(format);
        }
    }

    /// <inheritdoc/>
    public ValueTask<AudioFrame?> DecodeAsync(MediaPacket packet)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureInitialized();
        ArgumentNullException.ThrowIfNull(packet);

        // 原生调用钉在调度线程（线程亲和）；调用方同步取结果。
        AudioFrame? frame = _dispatcher!.Invoke(() =>
        {
            // 管线在 DecodeAsync 返回后立即释放 packet；输入槽受阻留队的包必须自持独立副本。
            _pendingInput.Enqueue(PendingPacket.CopyFrom(packet));
            FeedInput();
            DrainOutput(timeoutUs: 0);
            return _pendingFrames.Count > 0 ? _pendingFrames.Dequeue() : null;
        });
        return new ValueTask<AudioFrame?>(frame);
    }

    private void EnsureInitialized()
    {
        if (!_initialized || _codec == nint.Zero)
            throw new InvalidOperationException("OpenHarmonyAudioDecoder 尚未 Initialize。");
    }

    /// <summary>声道数转标准声道布局位掩码（OH_AudioChannelLayout，取值来自 NDK native_audio_channel_layout.h）。
    /// 未知声道数返回 UNKNOWN(0)，由解码器自行判定。</summary>
    /// <param name="channels">声道数。</param>
    /// <returns>布局位掩码。</returns>
    private static long ChannelLayoutFor(int channels)
        => channels switch
        {
            1 => 1L << 2,                                  // MONO = FRONT_CENTER
            2 => (1L << 0) | (1L << 1),                    // STEREO = FRONT_LEFT | FRONT_RIGHT
            3 => (1L << 0) | (1L << 1) | (1L << 3),        // 2.1 = STEREO | LFE
            4 => (1L << 0) | (1L << 1) | (1L << 4) | (1L << 5), // QUAD = FRONT | BACK
            6 => (1L << 0) | (1L << 1) | (1L << 2) | (1L << 3) | (1L << 4) | (1L << 5), // 5.1
            8 => (1L << 0) | (1L << 1) | (1L << 2) | (1L << 3) | (1L << 4) | (1L << 5) | (1L << 9) | (1L << 10), // 7.1
            _ => 0L,
        };
}
