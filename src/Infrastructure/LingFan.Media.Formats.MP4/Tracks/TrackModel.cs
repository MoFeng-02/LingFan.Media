namespace LingFan.Media.Formats.MP4.Tracks;

/// <summary>
/// 单条轨道的解析中间模型（moov 走读产物；契约 <see cref="MediaTrack"/> 由构建器据此生成）。
/// </summary>
/// <remarks>
/// 可变类而非 record：moov 内 box 顺序不保证（tkhd/mdia/elst 到达顺序任意），
/// 走读过程逐 box 回填字段。仅在本工程内流转，不出公共面。
/// </remarks>
internal sealed class TrackModel
{
    /// <summary>容器轨道 ID（tkhd）。</summary>
    public uint TrackId;

    /// <summary>处理器类型 FourCC（hdlr：vide/soun/hint/meta 等）。</summary>
    public uint HandlerType;

    /// <summary>媒体时间刻度（mdhd，采样表时间单位）。</summary>
    public uint MediaTimescale;

    /// <summary>媒体时长（mdhd，timescale 单位）。</summary>
    public ulong MediaDuration;

    /// <summary>轨道时长（tkhd，影片 timescale 单位）。</summary>
    public ulong TrackDuration;

    /// <summary>语言码（mdhd，可为 null）。</summary>
    public string? Language;

    /// <summary>显示宽度（tkhd，音频轨 0）。</summary>
    public int DisplayWidth;

    /// <summary>显示高度（tkhd）。</summary>
    public int DisplayHeight;

    /// <summary>显示旋转角（tkhd matrix）。</summary>
    public int RotationDegrees;

    /// <summary>采样条目 FourCC（stsd 首条目：avc1/avc3/hev1/hvc1/mp4a 等）。</summary>
    public uint SampleEntryType;

    /// <summary>采样条目内编码宽高（stsd 视频条目；与 tkhd 显示尺寸可不同）。</summary>
    public int CodedWidth;

    /// <summary>采样条目内编码高度。</summary>
    public int CodedHeight;

    /// <summary>解码器私有配置原始字节（avcC/hvcC box 载荷，原样透传给解码器）。</summary>
    public byte[]? CodecConfiguration;

    /// <summary>elst 单 entry 的 media_time 平移（媒体 timescale 单位；无 elst 为 0）。</summary>
    public long EditMediaTime;

    /// <summary>elst 空编辑（media_time==-1）的呈现延迟（影片 timescale 单位；无为 0）。</summary>
    public ulong EditEmptyDuration;

    /// <summary>采样表是否已解析（stbl 走读完成标志）。</summary>
    public SampleTable.SampleIndex? Samples;

    /// <summary>是否为视频轨道（hdlr=vide）。</summary>
    public bool IsVideo => HandlerType == Container.BoxTypes.HandlerVideo;
}