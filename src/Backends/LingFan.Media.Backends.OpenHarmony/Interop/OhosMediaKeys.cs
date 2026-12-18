namespace LingFan.Media.Backends.OpenHarmony.Interop;

/// <summary>
/// OpenHarmony 媒体键名读取器：NDK 的 OH_MD_KEY_* / OH_AVCODEC_MIMETYPE_* 是原生库导出的
/// const char* 变量（不是宏），经 NativeLibrary 导出符号解析一次并缓存为托管字符串。
/// </summary>
/// <remarks>
/// <para>键名符号全部由 libnative_media_codecbase.so 导出（经 llvm-nm 对 sysroot 库核实）。
/// 解析失败（符号缺失/库不在场）抛 <see cref="EntryPointNotFoundException"/> /
/// <see cref="DllNotFoundException"/>，由调用方的平台门控与打开路径转成显式失败，不静默降级。</para>
/// <para>AOT 兼容：NativeLibrary API 无反射；缓存以静态只读字段惰性初始化（Lazy 语义由
/// 静态构造保证线程安全）。仅应在 OpenHarmony 运行时调用。</para>
/// </remarks>
internal static class OhosMediaKeys
{
    private static readonly nint s_lib = NativeLibrary.Load(OhosLibraries.CodecBase);

    /// <summary>轨道类型（int32，OH_MediaType）。</summary>
    public static string TrackType => Read("OH_MD_KEY_TRACK_TYPE");

    /// <summary>编解码 MIME（char*）。</summary>
    public static string CodecMime => Read("OH_MD_KEY_CODEC_MIME");

    /// <summary>时长（int64，微秒）。</summary>
    public static string Duration => Read("OH_MD_KEY_DURATION");

    /// <summary>比特率（int64，bps）。</summary>
    public static string Bitrate => Read("OH_MD_KEY_BITRATE");

    /// <summary>视频宽度（int32，像素）。</summary>
    public static string Width => Read("OH_MD_KEY_WIDTH");

    /// <summary>视频高度（int32，像素）。</summary>
    public static string Height => Read("OH_MD_KEY_HEIGHT");

    /// <summary>像素格式（int32，OH_AVPixelFormat）。</summary>
    public static string PixelFormat => Read("OH_MD_KEY_PIXEL_FORMAT");

    /// <summary>帧率（double）。</summary>
    public static string FrameRate => Read("OH_MD_KEY_FRAME_RATE");

    /// <summary>音频采样率（int32，Hz）。</summary>
    public static string AudioSampleRate => Read("OH_MD_KEY_AUD_SAMPLE_RATE");

    /// <summary>音频声道数（int32）。</summary>
    public static string AudioChannelCount => Read("OH_MD_KEY_AUD_CHANNEL_COUNT");

    /// <summary>音频声道布局（int64 位掩码，OH_AudioChannelLayout；同步模式 Configure 必选）。</summary>
    public static string ChannelLayout => Read("OH_MD_KEY_CHANNEL_LAYOUT");

    /// <summary>音频采样格式（int32，OH_BitsPerSample）。</summary>
    public static string AudioSampleFormat => Read("OH_MD_KEY_AUDIO_SAMPLE_FORMAT");

    /// <summary>每采样位数（int32）。</summary>
    public static string BitsPerCodedSample => Read("OH_MD_KEY_BITS_PER_CODED_SAMPLE");

    /// <summary>编解码器配置数据（uint8*，SPS/PPS 或 AudioSpecificConfig）。</summary>
    public static string CodecConfig => Read("OH_MD_KEY_CODEC_CONFIG");

    /// <summary>AAC 是否 ADTS 封装（int32，0=raw+esds，1=ADTS）。</summary>
    public static string AacIsAdts => Read("OH_MD_KEY_AAC_IS_ADTS");

    /// <summary>轨道数（int32）。</summary>
    public static string TrackCount => Read("OH_MD_KEY_TRACK_COUNT");

    /// <summary>语言（char*）。</summary>
    public static string Language => Read("OH_MD_KEY_LANGUAGE");

    /// <summary>标题（char*）。</summary>
    public static string Title => Read("OH_MD_KEY_TITLE");

    /// <summary>显示旋转（int32，0/90/180/270）。</summary>
    public static string Rotation => Read("OH_MD_KEY_ROTATION");

    /// <summary>视频行跨度（int32，字节；输出格式键）。</summary>
    public static string VideoStride => Read("OH_MD_KEY_VIDEO_STRIDE");

    /// <summary>视频切片高度（int32；输出格式键，Y 平面高度含对齐）。</summary>
    public static string VideoSliceHeight => Read("OH_MD_KEY_VIDEO_SLICE_HEIGHT");

    /// <summary>解码可见宽度（int32，只读输出键）。</summary>
    public static string VideoPictureWidth => Read("OH_MD_KEY_VIDEO_PIC_WIDTH");

    /// <summary>解码可见高度（int32，只读输出键）。</summary>
    public static string VideoPictureHeight => Read("OH_MD_KEY_VIDEO_PIC_HEIGHT");

    /// <summary>色彩范围标志（int32，0=limited 1=full）。</summary>
    public static string RangeFlag => Read("OH_MD_KEY_RANGE_FLAG");

    /// <summary>色彩原色（int32，OH_ColorPrimary）。</summary>
    public static string ColorPrimaries => Read("OH_MD_KEY_COLOR_PRIMARIES");

    /// <summary>传输特性（int32，OH_TransferCharacteristic）。</summary>
    public static string TransferCharacteristics => Read("OH_MD_KEY_TRANSFER_CHARACTERISTICS");

    /// <summary>矩阵系数（int32，OH_MatrixCoefficient）。</summary>
    public static string MatrixCoefficients => Read("OH_MD_KEY_MATRIX_COEFFICIENTS");

    /// <summary>最大输入尺寸（int32，字节）。</summary>
    public static string MaxInputSize => Read("OH_MD_KEY_MAX_INPUT_SIZE");

    /// <summary>缓冲时长（int64，微秒；随输入包透传帧时长）。</summary>
    public static string BufferDuration => Read("OH_MD_KEY_BUFFER_DURATION");

    /// <summary>使能同步模式（int32，1=同步查询；不配置默认异步，Query 系接口报 OperateNotPermit）。</summary>
    public static string EnableSyncMode => Read("OH_MD_KEY_ENABLE_SYNC_MODE");

    /// <summary>视频解码器按解码序输出（int32，1=解码序 0=呈现序；API 26）。</summary>
    public static string VideoDecoderOutputInDecodingOrder => Read("OH_MD_KEY_VIDEO_DECODER_OUTPUT_IN_DECODING_ORDER");

    /// <summary>H.264/AVC 视频 MIME 值。</summary>
    public static string MimeVideoAvc => Read("OH_AVCODEC_MIMETYPE_VIDEO_AVC");

    /// <summary>H.265/HEVC 视频 MIME 值。</summary>
    public static string MimeVideoHevc => Read("OH_AVCODEC_MIMETYPE_VIDEO_HEVC");

    /// <summary>AV1 视频 MIME 值。</summary>
    public static string MimeVideoAv1 => Read("OH_AVCODEC_MIMETYPE_VIDEO_AV1");

    /// <summary>VP9 视频 MIME 值。</summary>
    public static string MimeVideoVp9 => Read("OH_AVCODEC_MIMETYPE_VIDEO_VP9");

    /// <summary>MPEG-4 Part 2 视频 MIME 值。</summary>
    public static string MimeVideoMpeg4 => Read("OH_AVCODEC_MIMETYPE_VIDEO_MPEG4");

    /// <summary>AAC 音频 MIME 值。</summary>
    public static string MimeAudioAac => Read("OH_AVCODEC_MIMETYPE_AUDIO_AAC");

    /// <summary>MP3 音频 MIME 值。</summary>
    public static string MimeAudioMpeg => Read("OH_AVCODEC_MIMETYPE_AUDIO_MPEG");

    /// <summary>FLAC 音频 MIME 值。</summary>
    public static string MimeAudioFlac => Read("OH_AVCODEC_MIMETYPE_AUDIO_FLAC");

    /// <summary>Opus 音频 MIME 值。</summary>
    public static string MimeAudioOpus => Read("OH_AVCODEC_MIMETYPE_AUDIO_OPUS");

    /// <summary>Vorbis 音频 MIME 值。</summary>
    public static string MimeAudioVorbis => Read("OH_AVCODEC_MIMETYPE_AUDIO_VORBIS");

    /// <summary>AC-3 音频 MIME 值。</summary>
    public static string MimeAudioAc3 => Read("OH_AVCODEC_MIMETYPE_AUDIO_AC3");

    /// <summary>原始 PCM 音频 MIME 值。</summary>
    public static string MimeAudioRaw => Read("OH_AVCODEC_MIMETYPE_AUDIO_RAW");

    // 键名字符串一经解析即缓存：符号地址对应的字符串在库生命周期内不变。
    private static readonly Dictionary<string, string> s_cache = new(StringComparer.Ordinal);
    private static readonly object s_gate = new();

    /// <summary>读取导出符号指向的 ANSI 字符串并缓存。</summary>
    /// <param name="symbol">导出符号名（如 OH_MD_KEY_WIDTH）。</param>
    /// <returns>符号所指字符串。</returns>
    /// <exception cref="EntryPointNotFoundException">符号不存在。</exception>
    private static string Read(string symbol)
    {
        lock (s_gate)
        {
            if (s_cache.TryGetValue(symbol, out var cached)) return cached;
            nint addr = NativeLibrary.GetExport(s_lib, symbol);
            // 导出的是 const char* 变量：先取变量值（指针），再按指针读字符串。
            nint strPtr = Marshal.ReadIntPtr(addr);
            string value = Marshal.PtrToStringAnsi(strPtr)
                ?? throw new EntryPointNotFoundException($"键名符号 {symbol} 指向空字符串。");
            s_cache[symbol] = value;
            return value;
        }
    }
}