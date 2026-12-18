using LingFan.Media.Backends.OpenHarmony.Interop;

namespace LingFan.Media.Backends.OpenHarmony.Decoders;

/// <summary>
/// 基于 OH_VideoDecoder 的视频解码器（Buffer 模式 + 同步查询，API 20+）。
/// 输出为共享内存 YUV 帧（CPU 拷贝路径）；GPU 零拷贝出帧由后续里程碑承载。
/// </summary>
/// <remarks>
/// <para><b>组件选择</b>：优先按能力查询选硬件组件（CreateByName），失败回落软件组件；
/// 选择结果经 <see cref="IsHardwareAccelerated"/> 如实自报。</para>
/// <para><b>异步策略</b>：DecodeAsync/FlushAsync 为热路径，内部同步原生调用，
/// 返回已完成 ValueTask（非伪异步）；Initialize 为同步初始化。</para>
/// <para><b>呈现序</b>：解码器可能按解码序吐帧（B 帧），经重排缓冲按 PTS 升序交付
/// （Reorder 分部），下游同步管线收到的始终是呈现序。</para>
/// <para><b>仅 OpenHarmony 可用</b>：非 OHOS 运行时 Initialize 抛 <see cref="PlatformNotSupportedException"/>。</para>
/// <para><b>分部划分</b>：Feed 管输入喂入；Drain 管输出排空与 EOS 两阶段；
/// Output 管输出格式解析与帧提取；Reorder 管呈现序重排；Lifecycle 管复位与释放。</para>
/// </remarks>
internal sealed partial class OpenHarmonyVideoDecoder : IVideoDecoder
{
    private readonly OpenHarmonyBackend _backend;
    private readonly ILogger<OpenHarmonyVideoDecoder> _logger;

    private nint _codec;
    private string _codecName = "unknown";
    private bool _hardwareDecoder;

    private VideoCodec _codecType = VideoCodec.Unknown;
    private VideoSettings _settings = null!;
    private bool _initialized;
    private bool _disposed;

    // 输出布局（首帧后从输出描述读取；stride/sliceHeight 含对齐，picWidth/picHeight 为可见区）。
    private bool _outputFormatRead;
    private int _stride;
    private int _sliceHeight;
    private int _visibleWidth;
    private int _visibleHeight;
    private PixelFormat _outputPixelFormat = PixelFormat.NV12;
    private VideoColorInfo _colorInfo;

    // 诊断计数
    private int _packetsFed;
    private int _framesProduced;

    // 帧时长兜底（输出缓冲未带 BUFFER_DURATION 时用最近输入包时长）。
    private TimeSpan _frameDurationHint;

    /// <summary>初始化 OpenHarmony 视频解码器的新实例。</summary>
    /// <param name="backend">后端入口。</param>
    /// <param name="logger">日志器。</param>
    public OpenHarmonyVideoDecoder(OpenHarmonyBackend backend, ILogger<OpenHarmonyVideoDecoder> logger)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc/>
    public VideoCodec Codec => _codecType;

    /// <inheritdoc/>
    public bool IsHardwareAccelerated => _hardwareDecoder;

    /// <inheritdoc/>
    public Task InitializeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.CompletedTask; // 接口契约：实际初始化在参数化 Initialize
    }

    /// <inheritdoc/>
    public void Initialize(VideoCodec codec, VideoSettings settings)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_initialized)
            throw new InvalidOperationException("OpenHarmonyVideoDecoder 已初始化，不可重复初始化。");
        ArgumentNullException.ThrowIfNull(settings);
        OpenHarmonyRuntime.EnsureOpenHarmony();

        string mime = OpenHarmonyCodecMaps.VideoCodecToMime(codec)
            ?? throw new NotSupportedException($"OpenHarmony 后端不支持视频编解码器 {codec}。");
        int width = settings.Width ?? 0;
        int height = settings.Height ?? 0;
        if (width <= 0 || height <= 0)
            throw new NotSupportedException("OpenHarmony 视频解码要求轨道提供宽高（Configure 必填）。");

        _codecType = codec;
        _settings = settings;

        bool wantHardware = _backend.Options.PreferHardwareDecoder && settings.EnableHardwareAcceleration;
        if (wantHardware && TryCreateHardware(mime, out string hwName))
        {
            if (TryConfigureAndStart(hwName, mime, width, height, settings, byName: true))
            {
                _hardwareDecoder = true;
                _codecName = hwName;
                _initialized = true;
                LogInitialized();
                return;
            }
            _logger.LogWarning("[OHOS-VID] 硬件组件 {Name} 初始化失败，回落软件解码", hwName);
        }

        if (TryConfigureAndStart(null, mime, width, height, settings, byName: false))
        {
            _hardwareDecoder = false;
            _codecName = "default";
            _initialized = true;
            LogInitialized();
            return;
        }
        throw new NotSupportedException($"OpenHarmony 视频解码器创建/配置失败（{mime} {width}x{height}）。");
    }

    private static bool TryCreateHardware(string mime, out string name)
    {
        name = string.Empty;
        nint cap = OhosAvCapability.OH_AVCodec_GetCapabilityByCategory(mime, false, OhosAvCodecCategory.Hardware);
        if (cap == nint.Zero) return false;
        if (!OhosAvCapability.OH_AVCapability_IsHardware(cap)) return false;
        nint namePtr = OhosAvCapability.OH_AVCapability_GetName(cap);
        if (namePtr == nint.Zero) return false;
        name = Marshal.PtrToStringUTF8(namePtr) ?? string.Empty;
        return name.Length > 0;
    }

    private bool TryConfigureAndStart(string? name, string mime, int width, int height,
        VideoSettings settings, bool byName)
    {
        nint codec = byName
            ? OhosVideoDecoder.OH_VideoDecoder_CreateByName(name!)
            : OhosVideoDecoder.OH_VideoDecoder_CreateByMime(mime);
        if (codec == nint.Zero) return false;

        nint format = OhosMediaCore.OH_AVFormat_CreateVideoFormat(mime, width, height);
        if (format == nint.Zero)
        {
            OhosVideoDecoder.OH_VideoDecoder_Destroy(codec);
            return false;
        }
        try
        {
            // 请求 NV12 输出；实际格式以输出描述为准（Output 分部按实际值提取）。
            OhosMediaCore.OH_AVFormat_SetIntValue(format, OhosMediaKeys.PixelFormat, (int)OhosAvPixelFormat.Nv12);
            // 同步模式必须显式使能（官方契约：不配置默认异步，Query 系接口报 OperateNotPermit）；
            // 且 Configure 前不得 RegisterCallback，否则仍为异步。
            OhosMediaCore.OH_AVFormat_SetIntValue(format, OhosMediaKeys.EnableSyncMode, 1);
            if (!settings.CodecConfiguration.IsEmpty)
            {
                OhosMediaCore.OH_AVFormat_SetBuffer(format, OhosMediaKeys.CodecConfig,
                    in settings.CodecConfiguration.Span[0], (nuint)settings.CodecConfiguration.Length);
            }

            var err = OhosVideoDecoder.OH_VideoDecoder_Configure(codec, format);
            if (err != OhosAvErrCode.Ok) { _logger.LogDebug("[OHOS-VID] Configure 失败：{Err}", err); return DestroyAndFail(codec); }
            err = OhosVideoDecoder.OH_VideoDecoder_Prepare(codec);
            if (err != OhosAvErrCode.Ok) { _logger.LogDebug("[OHOS-VID] Prepare 失败：{Err}", err); return DestroyAndFail(codec); }
            err = OhosVideoDecoder.OH_VideoDecoder_Start(codec);
            if (err != OhosAvErrCode.Ok) { _logger.LogDebug("[OHOS-VID] Start 失败：{Err}", err); return DestroyAndFail(codec); }
        }
        finally
        {
            OhosMediaCore.OH_AVFormat_Destroy(format);
        }

        _codec = codec;
        return true;
    }

    private bool DestroyAndFail(nint codec)
    {
        OhosVideoDecoder.OH_VideoDecoder_Destroy(codec);
        return false;
    }

    private void LogInitialized()
    {
        _logger.LogInformation("[OHOS-VID] 初始化：{Codec} {Width}x{Height} 组件={Name} 硬件={Hw}",
            _codecType, _settings.Width, _settings.Height, _codecName, _hardwareDecoder);
    }

    /// <inheritdoc/>
    public ValueTask<VideoFrame?> DecodeAsync(MediaPacket packet)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureInitialized();
        ArgumentNullException.ThrowIfNull(packet);

        // 管线在 DecodeAsync 返回后立即释放 packet；输入槽受阻留队的包必须自持独立副本。
        _pendingInput.Enqueue(PendingPacket.CopyFrom(packet));
        FeedInput();
        DrainOutput(timeoutUs: 0);

        if (_pendingFrames.Count > 0)
            return new ValueTask<VideoFrame?>(_pendingFrames.Dequeue());
        return new ValueTask<VideoFrame?>((VideoFrame?)null);
    }
}
