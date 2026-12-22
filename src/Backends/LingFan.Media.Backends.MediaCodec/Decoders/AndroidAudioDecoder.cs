using System.Runtime.InteropServices;
using Android.Media;
using Java.Nio;
// 本后端命名空间段为 ...MediaCodec，会遮蔽类型 Android.Media.MediaCodec -> 用不撞名的别名。
using AndroidMediaCodec = Android.Media.MediaCodec;

namespace LingFan.Media.Backends.MediaCodec.Decoders;

/// <summary>
/// 基于托管 <see cref="AndroidMediaCodec"/> 的音频解码器（ByteBuffer 软件输出路径，输出 PCM；net-android 内置，非手写 P/Invoke）。
/// </summary>
/// <remarks>
/// <para><b>异步策略</b>：<see cref="DecodeAsync"/> / <see cref="FlushAsync"/> 为热路径，内部同步托管调用，
/// 返回 <see cref="ValueTask.FromResult{TResult}"/>；队列满时在有界预算内驱动解码推进，不做无界等待。</para>
/// <para><b>解码循环</b>：<c>_pendingInput</c> + <c>_pendingFrames</c> FIFO，均有明确上限；单包解出 0/1 帧。
/// 内部队列满时 <see cref="DecodeAsync"/> 继续喂入/排空并返回至多一帧；长时间零进展抛异常交由管线上报故障。</para>
/// <para><b>输出 PCM</b>：ByteBuffer 模式直接吐解码后 PCM；采样格式由输出格式 <c>pcm-encoding</c> 决定
/// （16-bit / float / 32-bit -> S16/F32/S32）。8-bit 与 24-bit 打包（3 字节/样本）无对应枚举，
/// 直接抛 <see cref="NotSupportedException"/>。</para>
/// <para><b>仅 Android 可用</b>：非 Android 运行时 <see cref="Initialize"/> 抛 <see cref="PlatformNotSupportedException"/>。</para>
/// </remarks>
internal sealed partial class AndroidAudioDecoder : IAudioDecoder
{
    private readonly AndroidBackend _backend;
    private readonly ILogger<AndroidAudioDecoder> _logger;

    private AndroidMediaCodec? _codec;
    private readonly Queue<MediaPacket> _pendingInput = new();
    private readonly Queue<AudioFrame> _pendingFrames = new();
    private MediaPacket? _deferredInput;   // 待喂队列满时接收的单个交接包（总上界为队列上限 + 1）
    private long _pendingInputBytes;
    private long _pendingFrameBytes;
    private int _inputBufferCapacity;      // 已观测到的输入缓冲最小容量（字节），用于入队前校验单包大小
    private Exception? _feedError;         // 不可恢复的喂入/停滞故障：锁存后每次调用都抛出，Reset 清除

    private AudioCodec _codecType = AudioCodec.Unknown;
    private AudioSettings _settings = null!;
    private SampleFormat _sampleFormat = SampleFormat.S16;
    private int _outputSampleRate;
    private int _outputChannels;
    private bool _initialized;
    private bool _disposed;

    // MediaCodec dequeue 返回码（int）：-1=TRY_AGAIN、-2=FORMAT_CHANGED、-3=BUFFERS_CHANGED。
    // BufferInfo 的 flags 位（公开 AOSP 值）：1=KEY_FRAME、2=CODEC_CONFIG、4=END_OF_STREAM。
    private const int InfoTryAgainLater = -1;
    private const int InfoOutputFormatChanged = -2;
    private const int InfoOutputBuffersChanged = -3;
    private const int FlagEndOfStream = 4;
    private const int LogInterval = 64;

    // 诊断计数（周期性日志定位 dequeue 是否恒 TRY_AGAIN）
    private long _drainCalls, _drainTryAgain, _drainProduced;
    private int _packetsFed;
    // 喂入侧可见性：输入槽阻塞与已喂入计数（诊断「解码器吃包不吐帧」还是「根本喂不进」）。
    private long _inputQueued, _inputBlocked;
    private long _inputBufferNull; // GetInputBuffer 返回 null 的次数（异常，包保留重试）
    private bool _eosQueued;     // EOS 已入队（FlushAsync 重试语义，Reset 清零）
    private bool _eosOutputSeen; // 解码器已回报输出 EOS（DRAIN 完成判据）

    public AndroidAudioDecoder(AndroidBackend backend, ILogger<AndroidAudioDecoder> logger)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc/>
    public AudioCodec Codec => _codecType;

    /// <inheritdoc/>
    public bool IsHardwareAccelerated => false;

    /// <inheritdoc/>
    public int OutputSampleRate => _outputSampleRate;

    /// <inheritdoc/>
    public int OutputChannels => _outputChannels;

    /// <inheritdoc/>
    public void Initialize(AudioCodec codec, AudioSettings settings)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_initialized) throw new InvalidOperationException("AndroidAudioDecoder 已初始化，不可重复 Initialize。");

        if (!OperatingSystem.IsAndroid())
            throw new PlatformNotSupportedException(
                "Android 音频解码器仅支持 Android 运行时。请使用 FFmpeg 作为跨平台后端。");

        string? mime = AndroidCodecMaps.AudioCodecToMime(codec);
        if (mime is null)
            throw new NotSupportedException($"Android MediaCodec 不支持的音频编解码器: {codec}");

        _codecType = codec;
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));

        var codecObj = AndroidMediaCodec.CreateDecoderByType(mime);
        try
        {
            using var fmt = new MediaFormat();
            fmt.SetString(MediaFormat.KeyMime, mime);

            // 部分解码器 configure 要求显式 sample-rate/channel-count，仅 csd-0 推导不足会报错；
            // MediaPlayer 已从轨道信息透传（见 AudioSettings.SourceSampleRate/Channels）。
            if (settings.SourceSampleRate is > 0)
                fmt.SetInteger(MediaFormat.KeySampleRate, settings.SourceSampleRate.Value);
            if (settings.SourceChannels is > 0)
                fmt.SetInteger(MediaFormat.KeyChannelCount, settings.SourceChannels.Value);

            var csd = settings.CodecConfiguration;
            if (csd.Length > 0)
                fmt.SetByteBuffer("csd-0", ByteBuffer.Wrap(csd.ToArray())); // 键 "csd-0"（AOSP KEY_CSD0）

            codecObj.Configure(fmt, null, null, 0); // surface/crypto=null -> ByteBuffer 输出
            codecObj.Start();

            // 输出格式：采样率 / 声道数 / PCM 编码（采样格式）。
            // 注意：getOutputFormat 可能返回推测值——HE-AAC v2 码流参数 22050Hz/1ch，start 后初始报
            // 22050Hz/1ch，首帧 FORMAT_CHANGED 后才上报真实 44100Hz/2ch（SBR+PS 上采样）。FORMAT_CHANGED
            // 只在有输入包后触发，真实格式由首帧后的 FORMAT_CHANGED 经 RefreshOutputFormat 刷新，输出端
            // 按帧格式运行时重协商，此处无需也无法探测。
            // getOutputFormat 无参重载在 .NET 绑定映射为 OutputFormat 属性（GetOutputFormat(int) 为按输出缓冲索引的重载）
            using var outFmt = codecObj.OutputFormat;
            ReadOutputParams(outFmt);

            // HE-AAC（SBR/PS）真实输出格式提前纠正：容器/初始 OutputFormat 只暴露核心 LC 参数
            // （如 22050Hz/1ch），SBR 翻倍采样率、PS 上混立体声，首帧 FORMAT_CHANGED 才上报真实值。
            // 此处从 AudioSpecificConfig（csd-0）提前推断，供音频输出以正确格式一次性初始化，
            // 避免首帧重建播放器 + 主时钟重开（起播死区）。推断失败保持原值，帧级重协商兜底（零回归）。
            if (codec == AudioCodec.AAC
                && TryParseAacOutputFormat(settings.CodecConfiguration, out int sbrRate, out int sbrChannels))
            {
                _outputSampleRate = sbrRate;
                _outputChannels = sbrChannels;
            }
        }
        catch
        {
            codecObj.Release();
            throw;
        }

        _codec = codecObj;
        _initialized = true;
        _logger.LogInformation("[ANDROID-AUD] 初始化完成: {Codec} → {Mime}, {Rate}Hz/{Ch}ch, {Fmt}",
            codec, mime, _outputSampleRate, _outputChannels, _sampleFormat);
    }

    /// <inheritdoc/>
    public Task InitializeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }
}
