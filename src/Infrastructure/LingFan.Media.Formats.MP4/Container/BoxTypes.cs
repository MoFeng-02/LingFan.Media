namespace LingFan.Media.Formats.MP4.Container;

/// <summary>
/// ISO BMFF box 类型标识（FourCC）。集中声明避免散落的魔数字面量。
/// </summary>
/// <remarks>
/// <para>值为 4 字节 ASCII 按文件字节序打包的大端 uint（首字符在最高字节），
/// 与 <see cref="BoxHeader.Type"/> 的读出口径一致；行尾注释给出对应 FourCC 文本。</para>
/// <para>编译期常量（switch case 可用）；<see cref="FourCC"/> 供运行期把文本转同一编码，
/// 两者一致性由探针用例断言（src/Tools/Mp4DemuxProbe/Cases/OfflineCases.cs 的 FourCC常量一致 一例）。
/// 仅收录本实现消费的 box；未收录类型按未知 box 跳过。</para>
/// </remarks>
internal static class BoxTypes
{
    /// <summary>文件类型与兼容性声明（ftyp）。</summary>
    public const uint Ftyp = 0x66747970; // ftyp
    /// <summary>影片元数据容器（moov）。</summary>
    public const uint Moov = 0x6D6F6F76; // moov
    /// <summary>影片头：timescale 与总时长（mvhd）。</summary>
    public const uint Mvhd = 0x6D766864; // mvhd
    /// <summary>轨道容器（trak）。</summary>
    public const uint Trak = 0x7472616B; // trak
    /// <summary>轨道头：轨道 ID/时长/显示尺寸与变换矩阵（tkhd）。</summary>
    public const uint Tkhd = 0x746B6864; // tkhd
    /// <summary>编辑列表容器（edts）。</summary>
    public const uint Edts = 0x65647473; // edts
    /// <summary>编辑列表：媒体时间到呈现时间的映射（elst）。</summary>
    public const uint Elst = 0x656C7374; // elst
    /// <summary>媒体容器（mdia）。</summary>
    public const uint Mdia = 0x6D646961; // mdia
    /// <summary>媒体头：媒体 timescale 与时长（mdhd）。</summary>
    public const uint Mdhd = 0x6D646864; // mdhd
    /// <summary>处理器声明：轨道语义类型 vide/soun 等（hdlr）。</summary>
    public const uint Hdlr = 0x68646C72; // hdlr
    /// <summary>媒体信息容器（minf）。</summary>
    public const uint Minf = 0x6D696E66; // minf
    /// <summary>采样表容器（stbl）。</summary>
    public const uint Stbl = 0x7374626C; // stbl
    /// <summary>采样描述：编解码器类型与私有配置 avcC/hvcC（stsd）。</summary>
    public const uint Stsd = 0x73747364; // stsd
    /// <summary>解码时间->采样数表（stts）。</summary>
    public const uint Stts = 0x73747473; // stts
    /// <summary>合成时间偏移表：PTS-DTS 偏移，v1 允许负值（ctts）。</summary>
    public const uint Ctts = 0x63747473; // ctts
    /// <summary>采样->chunk 映射表（stsc）。</summary>
    public const uint Stsc = 0x73747363; // stsc
    /// <summary>采样字节大小表：恒定或逐采样（stsz）。</summary>
    public const uint Stsz = 0x7374737A; // stsz
    /// <summary>chunk 文件偏移表：32 位（stco）。</summary>
    public const uint Stco = 0x7374636F; // stco
    /// <summary>chunk 文件偏移表：64 位（co64）。</summary>
    public const uint Co64 = 0x636F3634; // co64
    /// <summary>同步采样表：可独立解码的关键帧索引（stss）。</summary>
    public const uint Stss = 0x73747373; // stss
    /// <summary>媒体数据（mdat）。</summary>
    public const uint Mdat = 0x6D646174; // mdat
    /// <summary>影片分片容器（moof）：分片 MP4 当前不支持，检出即显式拒绝。</summary>
    public const uint Moof = 0x6D6F6F66; // moof
    /// <summary>分片索引（sidx）：与 moof 同族，当前不支持。</summary>
    public const uint Sidx = 0x73696478; // sidx
    /// <summary>H.264 采样条目（参数集在带外）。</summary>
    public const uint Avc1 = 0x61766331; // avc1
    /// <summary>H.264 采样条目（参数集在带内）。</summary>
    public const uint Avc3 = 0x61766333; // avc3
    /// <summary>H.265 采样条目（参数集在带内）。</summary>
    public const uint Hev1 = 0x68657631; // hev1
    /// <summary>H.265 采样条目（参数集在带外）。</summary>
    public const uint Hvc1 = 0x68766331; // hvc1
    /// <summary>H.264 解码器配置记录（avcC）。</summary>
    public const uint AvcC = 0x61766343; // avcC
    /// <summary>H.265 解码器配置记录（hvcC）。</summary>
    public const uint HvcC = 0x68766343; // hvcC
    /// <summary>hdlr 处理器类型：视频轨。</summary>
    public const uint HandlerVideo = 0x76696465; // vide
    /// <summary>hdlr 处理器类型：音频轨。</summary>
    public const uint HandlerAudio = 0x736F756E; // soun

    /// <summary>把 4 字符 ASCII 标识打包为大端 uint（与常量声明同一编码，供运行期对照）。</summary>
    /// <param name="fourCc">恰好 4 个 ASCII 字符的 box 类型名。</param>
    /// <exception cref="ArgumentException">长度不为 4 或含非 ASCII 字符。</exception>
    public static uint FourCC(string fourCc)
    {
        if (fourCc.Length != 4)
            throw new ArgumentException("FourCC 必须恰好 4 个字符。", nameof(fourCc));
        uint v = 0;
        foreach (char c in fourCc)
        {
            if (c > 0x7F) throw new ArgumentException("FourCC 仅允许 ASCII 字符。", nameof(fourCc));
            v = (v << 8) | c;
        }
        return v;
    }
}