namespace LingFan.Media.Backends.MediaFoundation.Interop;

/// <summary>
/// MediaFoundation 常量与 GUID 定义。
/// </summary>
/// <remarks>
/// 仅 Windows 可用。非 Windows 平台不加载此模块（编译安全，运行时由 MFBackend 检测平台）。
/// </remarks>
internal static class MFConstants
{
    // MF_VERSION
    internal const int MF_VERSION = 0x00020070; // MF_API_VERSION_0x70 = Windows 10+

    // MFStartup flags
    internal const int MFSTARTUP_LITE = 0x00000001;
    internal const int MFSTARTUP_NOSOCKET = 0x00000002;
    internal const int MFSTARTUP_FULL = 0x00000000;

    // MF_SOURCE_READER_FLAG
    internal const int MF_SOURCE_READERF_ERROR = 0x00000001;
    internal const int MF_SOURCE_READERF_ENDOFSTREAM = 0x00000002;
    internal const int MF_SOURCE_READERF_NEWSTREAM = 0x00000004;
    internal const int MF_SOURCE_READERF_NATIVEMEDIATYPECHANGED = 0x00000010;
    internal const int MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED = 0x00000020;
    internal const int MF_SOURCE_READERF_STREAMTICK = unchecked((int)0x00000100);

    // MF_SOURCE_READER_CONTROL_FLAG
    internal const int MF_SOURCE_READER_CONTROLF_DRAIN = 0x00000001;

    // MF_SOURCE_READER_CONSTANTS（mfreadwrite.h）：伪流标识，非字面流索引。
    // 本 Demuxer 走逐流枚举 + 真实索引，不使用这些标识。
    internal const uint MF_SOURCE_READER_FIRST_VIDEO_STREAM = 0xFFFFFFFC;
    internal const uint MF_SOURCE_READER_FIRST_AUDIO_STREAM = 0xFFFFFFFD;
    internal const uint MF_SOURCE_READER_ALL_STREAMS = 0xFFFFFFFE;
    internal const uint MF_SOURCE_READER_MEDIASOURCE = 0xFFFFFFFF;

    // MF_PD_DURATION {6C990D33-BB8E-477A-8598-0D5D96FCD88A}（mfidl.h:6206）：
    // presentation descriptor 时长属性（UINT64，100ns 单位）。MF 不自动填充时长，
    // 须经 GetPresentationAttribute(MF_SOURCE_READER_MEDIASOURCE, MF_PD_DURATION) 查询。
    internal static readonly Guid MF_PD_DURATION = new(0x6c990d33, 0xbb8e, 0x477a, 0x85, 0x98, 0x0d, 0x5d, 0x96, 0xfc, 0xd8, 0x8a);

    // MF_MT_* attribute IDs (subset)
    internal static readonly Guid MF_MT_MAJOR_TYPE = new(0x48eba18e, 0xf8c9, 0x4687, 0xbf, 0x11, 0x0a, 0x74, 0xc9, 0xf9, 0x6a, 0x8f); // {48EBA18E-F8C9-4687-BF11-0A74C9F96A8F} 已运行时验证 SetInputType
    internal static readonly Guid MF_MT_SUBTYPE = new(0xf7e34c9a, 0x42e8, 0x4714, 0xb7, 0x4b, 0xcb, 0x29, 0xd7, 0x2c, 0x35, 0xe5);
    // H264/H265 解码必需：out-of-band SPS+PPS（Annex-B 序列头），设到输入媒体类型。
    // mfapi.h：{3C036DE7-3AD0-4C9E-9216-EE6D6AC21CB3}。
    internal static readonly Guid MF_MT_MPEG_SEQUENCE_HEADER = new(0x3c036de7, 0x3ad0, 0x4c9e, 0x92, 0x16, 0xee, 0x6d, 0x6a, 0xc2, 0x1c, 0xb3);

    /// <summary>MF_MT_MINIMUM_DISPLAY_APERTURE {D7388766-18FE-48C6-A177-EE894867C8C4}（mfapi.h）：
    /// Blob = MFVideoArea（16 字节：MFOffset OffsetX(4) + MFOffset OffsetY(4) + SIZE Area(8)）。
    /// 解码输出为宏块对齐编码尺寸（如 1920x1088），显示尺寸（1920x1080）从该属性取。</summary>
    internal static readonly Guid MF_MT_MINIMUM_DISPLAY_APERTURE = new(0xd7388766, 0x18fe, 0x48c6, 0xa1, 0x77, 0xee, 0x89, 0x48, 0x67, 0xc8, 0xc4);

    /// <summary>MFSampleExtension_CleanPoint {9CDF01D8-A0F0-43BA-B077-EAA06CBD728A}（mfapi.h）：
    /// sample 级 UINT32 属性，非零 = 关键帧（clean point / sync sample）。</summary>
    internal static readonly Guid MFSampleExtension_CleanPoint = new(0x9cdf01d8, 0xa0f0, 0x43ba, 0xb0, 0x77, 0xea, 0xa0, 0x6c, 0xbd, 0x72, 0x8a);

    /// <summary>MF_MT_MPEG4_SAMPLE_DESCRIPTION {261E9D83-9529-4B8F-A111-8B9C950A81A9}（mfapi.h）。
    /// MF MPEG-4 媒体源把 MP4 stsd 盒整体透传到该 Blob 属性；avcC（SPS/PPS）从中解析
    /// （媒体类型上通常无 MF_MT_MPEG_SEQUENCE_HEADER）。</summary>
    internal static readonly Guid MF_MT_MPEG4_SAMPLE_DESCRIPTION = new(0x261e9d83, 0x9529, 0x4b8f, 0xa1, 0x11, 0x8b, 0x9c, 0x95, 0x0a, 0x81, 0xa9);
    internal static readonly Guid MF_MT_FRAME_SIZE = new(0x1652c33d, 0xd6b2, 0x4012, 0xb8, 0x34, 0x72, 0x03, 0x08, 0x49, 0xa3, 0x7d);
    // 以下四个音频属性键取自 mfapi.h；GUID 写错时 GetUINT32 恒返回 MF_E_ATTRIBUTENOTFOUND。
    internal static readonly Guid MF_MT_FRAME_RATE = new(0xc459a2e8, 0x3d2c, 0x4e44, 0xb1, 0x32, 0xfe, 0xe5, 0x15, 0x6c, 0x7b, 0xb0);
    internal static readonly Guid MF_MT_AUDIO_SAMPLES_PER_SECOND = new(0x5faeeae7, 0x0290, 0x4c31, 0x9e, 0x8a, 0xc5, 0x34, 0xf6, 0x8d, 0x9d, 0xba);
    internal static readonly Guid MF_MT_AUDIO_NUM_CHANNELS = new(0x37e48bf5, 0x645e, 0x4c5b, 0x89, 0xde, 0xad, 0xa9, 0xe2, 0x9b, 0x69, 0x6a);
    internal static readonly Guid MF_MT_AUDIO_BITS_PER_SAMPLE = new(0xf2deb57f, 0x40fa, 0x4764, 0xaa, 0x33, 0xed, 0x4f, 0x2d, 0x1f, 0xf6, 0x69);

    // Major type GUIDs
    internal static readonly Guid MFMediaType_Video = new(0x73646976, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71);
    internal static readonly Guid MFMediaType_Audio = new(0x73647561, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71);

    // Video subtype GUIDs
    internal static readonly Guid MFVideoFormat_H264 = new(0x34363248, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71); // "H264"
    internal static readonly Guid MFVideoFormat_H265 = new(0x35363248, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71); // "H265"
    internal static readonly Guid MFVideoFormat_HEVC = new(0x43564548, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71); // "HEVC"（系统 H265 解码 MFT 注册的输入 subtype，hvc1/hev1 容器常用）
    internal static readonly Guid MFVideoFormat_HEVC_ES = new(0x53564548, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71); // "HEVS"（HEVC 裸流，FCC 与 mfapi.h:2314 对齐）
    internal static readonly Guid MFVideoFormat_NV12 = new(0x3231564e, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71); // "NV12"
    internal static readonly Guid MFVideoFormat_RGB32 = new(0x00000016, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71);

    // Audio subtype GUIDs
    internal static readonly Guid MFAudioFormat_PCM = new(0x00000001, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71);
    internal static readonly Guid MFAudioFormat_AAC = new(0x00001610, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71);
    internal static readonly Guid MFAudioFormat_MP3 = new(0x00000055, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71);

    // HRESULT
    internal const int S_OK = 0;
    internal const int E_NOTIMPL = unchecked((int)0x80004001);
    internal const int MF_E_NO_MORE_TYPES = unchecked((int)0xC00D36B9); // mferror.h
    internal const int MF_E_TRANSFORM_NEED_MORE_INPUT = unchecked((int)0xC00D6D72);
    internal const int MF_E_TRANSFORM_STREAM_CHANGE = unchecked((int)0xC00D6D61); // mferror.h
    internal const int MF_E_NOTACCEPTING = unchecked((int)0xC00D36B5); // ProcessInput：MFT 当前不接受更多输入（须先取输出）

    // MFT 枚举分类 GUID（MFTEnum 动态发现注册的解码 MFT，不硬编码 CLSID）。
    // mfapi.h：{d6c02d4b-6833-45b4-971a-05a4b04bab91}。
    internal static readonly Guid MFT_CATEGORY_VIDEO_DECODER = new(0xd6c02d4b, 0x6833, 0x45b4, 0x97, 0x1a, 0x05, 0xa4, 0xb0, 0x4b, 0xab, 0x91);

    // MFTEnumEx 枚举标志（mfapi.h:2018-2029 权威值；旧 MFTEnum 的 Flags 仍保留 0）。
    // 尤其 HEVC 视频扩展（Store 安装）注册为异步 MFT，MFTEnum 旧 API 枚举不到，必须用 MFTEnumEx
    // 并包含 ASYNCMFT + HARDWARE + UNTRUSTED_STOREMFT 才能发现。
    internal const uint MFT_ENUM_FLAG_SYNCMFT              = 0x00000001;
    internal const uint MFT_ENUM_FLAG_ASYNCMFT             = 0x00000002;
    internal const uint MFT_ENUM_FLAG_HARDWARE               = 0x00000004;
    internal const uint MFT_ENUM_FLAG_FIELDOFUSE           = 0x00000008;
    internal const uint MFT_ENUM_FLAG_LOCALMFT             = 0x00000010;
    internal const uint MFT_ENUM_FLAG_TRANSCODE_ONLY       = 0x00000020;
    internal const uint MFT_ENUM_FLAG_SORTANDFILTER        = 0x00000040;
    internal const uint MFT_ENUM_FLAG_ALL                  = 0x0000003F; // 同步+异步+硬件（含过滤）
    internal const uint MFT_ENUM_FLAG_UNTRUSTED_STOREMFT   = 0x00000400; // Store 下载的 MFT（HEVC 扩展）

    // MFTEnumEx 返回的 IMFActivate 上取 CLSID 的属性键（mftransform.h:1644 权威值）
    internal static readonly Guid MFT_TRANSFORM_CLSID_Attribute = new(0x6821c42b, 0x65a4, 0x4e82, 0x99, 0xbc, 0x9a, 0x88, 0x20, 0x5e, 0xcd, 0xc);

    // MFT 身份诊断（用于判定 SourceReader 内部到底选了「厂商硬件 MFT」还是「微软软件 MFT」）：
    // MFT_FRIENDLY_NAME_Attribute（mftransform.h 权威值 {314FFBAE-5B41-4C95-9C19-4E7D586FACE3}）—— 人类可读名，WCHAR*
    internal static readonly Guid MFT_FRIENDLY_NAME_Attribute = new(0x314ffbae, 0x5b41, 0x4c95, 0x9c, 0x19, 0x4e, 0x7d, 0x58, 0x6f, 0xac, 0xe3);
    // MFT_ENUM_HARDWARE_URL_Attribute（mftransform.h 权威值 {2FB866AC-B078-4942-AB6C-003D05CDA674}）
    // 官方判据：该属性【存在即为硬件 MFT（MFT_ENUM_FLAG_HARDWARE）】，不存在即软件 MFT。
    //    这是区分「AMD/NV 厂商硬件 MFT」与「微软内置软件 MFT（虽 D3D11_AWARE=1 但走 DXVA 后读回）」的唯一可靠依据。
    internal static readonly Guid MFT_ENUM_HARDWARE_URL_Attribute = new(0x2fb866ac, 0xb078, 0x4942, 0xab, 0x6c, 0x00, 0x3d, 0x05, 0xcd, 0xa6, 0x74);

    // IMFTransform IID（mftransform.h：{bf94c121-5b05-4e6f-8000-ba598961414d}）。
    internal static readonly Guid IID_IMFTransform = new(0xbf94c121, 0x5b05, 0x4e6f, 0x80, 0x00, 0xba, 0x59, 0x89, 0x61, 0x41, 0x4d);

    // DXVA 零拷贝所需 IID 与消息常量
    // IMFDXGIDeviceManager（mfobjects.h:6555 MIDL_INTERFACE 权威值 {EB533D5D-2DB6-40F8-97A9-494692014F07}）
    internal static readonly Guid IID_IMFDXGIDeviceManager = new(0xeb533d5d, 0x2db6, 0x40f8, 0x97, 0xa9, 0x49, 0x46, 0x92, 0x01, 0x4f, 0x07);
    // IMFDXGIBuffer（mfobjects.h:1825 MIDL_INTERFACE 权威值 {E7174CFA-1C9E-48B1-8866-626226BFC258}）
    // 注意前 4 字节易与 IMediaObject（d8ad0f58-5494-4102-97c5-ec798e59bcf4）混淆，两者完全不同。
    internal static readonly Guid IID_IMFDXGIBuffer = new(0xe7174cfa, 0x1c9e, 0x48b1, 0x88, 0x66, 0x62, 0x62, 0x26, 0xbf, 0xc2, 0x58);
    // ID3D11Texture2D（d3d11.h 权威值 {6F15AAF2-D208-4E89-9AB4-489535D34F9C}）
    internal static readonly Guid IID_ID3D11Texture2D = new(0x6f15aaf2, 0xd208, 0x4e89, 0x9a, 0xb4, 0x48, 0x95, 0x35, 0xd3, 0x4f, 0x9c);
    // ID3D10Multithread（d3d10.h:7119 DEFINE_GUID 权威值 {9B7E4E00-342C-4106-A19F-4F2704F689F0}）
    // DXVA 共享设备必须开多线程保护：解码 MFT 与渲染在不同线程访问同一 ID3D11Device，
    // 未开保护时 D3D11 运行时不做内部同步 则 竞态/设备移除（MSDN "Direct3D 11 Video APIs" 硬性要求）。
    internal static readonly Guid IID_ID3D10Multithread = new(0x9b7e4e00, 0x342c, 0x4106, 0xa1, 0x9f, 0x4f, 0x27, 0x04, 0xf6, 0x89, 0xf0);
    // MF_SA_D3D11_AWARE（mftransform.h:1618 权威值 {206B4FC8-FCF9-4C51-AFE3-9764369E33A0}）
    // MFT 属性：UINT32 非 0 表示该 MFT 支持 Direct3D 11 视频解码。发 SET_D3D_MANAGER 前必须探测——
    // 不 aware 的 MFT 对未知/不支持消息普遍返回 S_OK 忽略，会制造「假激活」。
    internal static readonly Guid MF_SA_D3D11_AWARE = new(0x206b4fc8, 0xfcf9, 0x4c51, 0xaf, 0xe3, 0x97, 0x64, 0x36, 0x9e, 0x33, 0xa0);
    // IMFMediaBuffer（mfobjects.h:798 MIDL_INTERFACE 权威值 {045FA593-8799-42B8-BC8D-8968C6453507}）
    internal static readonly Guid IID_IMFMediaBuffer = new(0x045fa593, 0x8799, 0x42b8, 0xbc, 0x8d, 0x89, 0x68, 0xc6, 0x45, 0x35, 0x07);
    // IMF2DBuffer（mfobjects.h:1452 MIDL_INTERFACE 权威值 {7DC9D5F9-9ED9-44EC-9BBF-0600BB589FBB}）
    // 末段是 ...9FBB 而非 ...9F56，两者差一位即 QI 必失败。
    internal static readonly Guid IID_IMF2DBuffer = new(0x7dc9d5f9, 0x9ed9, 0x44ec, 0x9b, 0xbf, 0x06, 0x00, 0xbb, 0x58, 0x9f, 0xbb);

    // SourceReader 内部 MFT 链诊断
    // IMFSourceReaderEx（mfreadwrite.h:644：{7B981CF0-560E-4116-9875-B099895F23D7}）：
    // GetTransformForStream 枚举 SourceReader 为某条流实际插入的 MFT 链；
    // 属性设置返回 S_OK 不代表被采纳，输出是否 DXGI 以真实样本 QI 为准。
    internal static readonly Guid IID_IMFSourceReaderEx = new(0x7b981cf0, 0x560e, 0x4116, 0x98, 0x75, 0xb0, 0x99, 0x89, 0x5f, 0x23, 0xd7);
    // MFT_CATEGORY_VIDEO_DECODER 已在上方（MFTEnum 用）定义，此处直接复用，勿重复声明。
    // MFT_CATEGORY_VIDEO_PROCESSOR（mfapi.h:1907 权威值 {302EA3FC-AA5F-47F9-9F7A-C2188BB16302}）
    // 出现在链上即零拷贝失效：VP 会把 DXGI 表面拉回系统内存做格式/尺寸转换。
    internal static readonly Guid MFT_CATEGORY_VIDEO_PROCESSOR = new(0x302ea3fc, 0xaa5f, 0x47f9, 0x9f, 0x7a, 0xc2, 0x18, 0x8b, 0xb1, 0x63, 0x02);
    // MFT_CATEGORY_VIDEO_EFFECT（mfapi.h:1882 权威值 {12E17C21-532C-4A6E-8A1C-40825A736397}）
    internal static readonly Guid MFT_CATEGORY_VIDEO_EFFECT = new(0x12e17c21, 0x532c, 0x4a6e, 0x8a, 0x1c, 0x40, 0x82, 0x5a, 0x73, 0x63, 0x97);
    // IMF2DBuffer2（mfobjects.h:1642 MIDL_INTERFACE 权威值 {33AE5EA6-4316-436F-8DDD-D73D22F829EC}）
    // 用途：NV12 CPU 回落路径取真值行跨度。样本落在系统内存时实际 pitch 常按 256 字节对齐
    //    （如 1080 到 1280），用 ConvertToContiguousBuffer 拿不到真值 -> 按紧凑 stride 拷贝 -> 画面横纹错位。
    //    必须 QI 此 IID 后 Lock2D 取真值 stride 与 scanline0，逐行拷贝到紧凑布局，下游渲染器零分支。
    // 注意：该路径只在「样本确实非 DXGI」时走；样本是 DXGI 纹理时直接走零拷贝，不经过本接口。
    internal static readonly Guid IID_IMF2DBuffer2 = new(0x33ae5ea6, 0x4316, 0x436f, 0x8d, 0xdd, 0xd7, 0x3d, 0x22, 0xf8, 0x29, 0xec);
    // MF_MT_VIDEO_NOMINAL_RANGE（mfapi.h:3225 权威值 {C21B8EE5-B956-4071-8DAF-325EDF5CAB11}）
    internal static readonly Guid MF_MT_VIDEO_NOMINAL_RANGE = new(0xc21b8ee5, 0xb956, 0x4071, 0x8d, 0xaf, 0x32, 0x5e, 0xdf, 0x5c, 0xab, 0x11);
    // MF_MT_DEFAULT_STRIDE {644B4E48-1E02-4516-B0EB-C01CA9D49AC6}（mfapi.h:3276；UINT32 存 INT32，可为负=bottom-up；单位字节）。
    // NV12 CPU 回落路径的行跨度来源。
    internal static readonly Guid MF_MT_DEFAULT_STRIDE = new(0x644b4e48, 0x1e02, 0x4516, 0xb0, 0xeb, 0xc0, 0x1c, 0xa9, 0xd4, 0x9a, 0xc6);

    // DXVA 设备能力探测（输出是否 DXGI 纹理仍以真实样本 QI 为准）
    // ID3D11VideoDevice（d3d11.h:13727：{10EC4D5B-975A-4689-B9E4-D0AAC30FE333}；勿与 VideoContext 混淆）
    internal static readonly Guid IID_ID3D11VideoDevice = new(0x10ec4d5b, 0x975a, 0x4689, 0xb9, 0xe4, 0xd0, 0xaa, 0xc3, 0x0f, 0xe3, 0x33);
    // D3D11_DECODER_PROFILE_H264_VLD_NOFGT（d3d11.h:10039）：H264 VLD 解码 profile（无 film grain）。
    internal static readonly Guid D3D11_DECODER_PROFILE_H264_VLD_NOFGT = new(0x1b81be68, 0xa0c7, 0x11d3, 0xb9, 0x84, 0x00, 0xc0, 0x4f, 0x2e, 0x73, 0xc5);
    // DXGI_FORMAT_NV12（dxgiformat.h:116）= 103。
    internal const int DXGI_FORMAT_NV12 = 103;
    // ID3D11Device（d3d11.h:15211 DEFINE_GUID 权威值 {DB6F6DDB-AC77-4E88-8253-819DF9BBF140}）
    // 勿与 ID3D11DeviceChild（1841E5C8-16B0-489B-BCC8-44CFB0D5DEAE）混淆：后者是前者的基接口，IID 不同。
    internal static readonly Guid IID_ID3D11Device = new(0xdb6f6ddb, 0xac77, 0x4e88, 0x82, 0x53, 0x81, 0x9d, 0xf9, 0xbb, 0xf1, 0x40);
    // D3D11_DECODER_PROFILE_H264_VLD_FGT（d3d11.h:10040 DEFINE_GUID 权威值 {1B81BE69-...}）标准 H264 VLD 带 film grain。
    internal static readonly Guid D3D11_DECODER_PROFILE_H264_VLD_FGT = new(0x1b81be69, 0xa0c7, 0x11d3, 0xb9, 0x84, 0x00, 0xc0, 0x4f, 0x2e, 0x73, 0xc5);
    // D3D11_DECODER_PROFILE_HEVC_VLD_MAIN（d3d11.h:10058 权威值 {5B11D51B-2F4C-4452-BCC3-09F2A1160CC0}）标准 HEVC 主规 VLD 解码 profile。
    internal static readonly Guid D3D11_DECODER_PROFILE_HEVC_VLD_MAIN = new(0x5b11d51b, 0x2f4c, 0x4452, 0xbc, 0xc3, 0x09, 0xf2, 0xa1, 0x16, 0x0c, 0xc0);
    // D3D11_DECODER_PROFILE_HEVC_VLD_MAIN10（d3d11.h:10059 权威值 {107AF0E0-EF1A-4D19-ABA8-67A163073D13}）HEVC Main10（10bit）VLD 解码 profile。
    internal static readonly Guid D3D11_DECODER_PROFILE_HEVC_VLD_MAIN10 = new(0x107af0e0, 0xef1a, 0x4d19, 0xab, 0xa8, 0x67, 0xa1, 0x63, 0x07, 0x3d, 0x13);


    // MFT_MESSAGE_SET_D3D_MANAGER = 0x2（mftransform.h:174）。
    //    D3D9(DXVA2) 与 D3D11(DXGI) 共用本消息，区别仅在 ulParam 传 IDirect3DDeviceManager9*
    //    还是 IMFDXGIDeviceManager*；不存在 SET_D3D11_MANAGER 枚举项。
    //    MFT 对未知消息返回 S_OK 静默忽略，消息号写错即全程软解。
    internal const int MFT_MESSAGE_SET_D3D_MANAGER = 0x00000002;

    // MFT_TRANSFORM_FLAGS_Attribute（mfapi.h:1640 权威值 {9359BB7E-6275-46C4-A025-1C01E45F1A86}）：UINT32 属性，
    // 低 bit0 = MFT_TRANSFORM_ASYNC（0x1）-> 异步 MFT（Store 安装的 HEVC 扩展等）。同步 MFT 该位为 0。
    internal static readonly Guid MF_TRANSFORM_FLAGS_Attribute = new(0x9359bb7e, 0x6275, 0x46c4, 0xa0, 0x25, 0x1c, 0x01, 0xe4, 0x5f, 0x1a, 0x86);

    // MFT 设置类型标志
    internal const int MFT_SET_TYPE_TEST_ONLY = 0x00000001;

    // SourceReader 自带硬解 + DXGI 出样所需属性键。
    // 在 MFCreateSourceReaderFromURL 的 attributes 上挂 D3D_MANAGER + ENABLE_HARDWARE_TRANSFORMS，
    // SourceReader 自行完成「选 MFT -> 发 SET_D3D_MANAGER -> 分配 DXGI 表面池」编排，
    // ReadSample 直接输出 DXGI 纹理样本。GUID 一律以 SDK 头文件为准。

    /// <summary>MF_SOURCE_READER_D3D_MANAGER {EC822DA2-E1E9-4B29-A0D8-563C719F5269}（mfreadwrite.h:290）。
    /// IUnknown 属性：把 <c>IMFDXGIDeviceManager*</c> 交给 SourceReader，令其内部解码 MFT 在该 D3D11 设备上
    /// 分配输出表面 则 ReadSample 返回的 IMFSample 其 buffer 可 QI 出 IMFDXGIBuffer（真 GPU 纹理，零拷贝）。
    /// 必须用 <c>IMFAttributes::SetUnknown</c>（slotIndex 24）写入，不能用 SetUINT64 传裸指针。</summary>
    internal static readonly Guid MF_SOURCE_READER_D3D_MANAGER = new(0xec822da2, 0xe1e9, 0x4b29, 0xa0, 0xd8, 0x56, 0x3c, 0x71, 0x9f, 0x52, 0x69);

    /// <summary>MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS {A634A91C-822B-41B9-A494-4DE4643612B0}（mfreadwrite.h:2071）。
    /// UINT32：非 0 允许 SourceReader/SinkWriter 使用硬件 MFT（GPU 厂商解码器）。
    /// 不设时只用软件 MFT 则 即便挂了 D3D manager 也拿不到 DXGI 表面。</summary>
    internal static readonly Guid MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS = new(0xa634a91c, 0x822b, 0x41b9, 0xa4, 0x94, 0x4d, 0xe4, 0x64, 0x36, 0x12, 0xb0);

    /// <summary>MF_SOURCE_READER_DISABLE_DXVA {AA456CFD-3943-4A1E-A77D-1838C0EA2E35}（mfreadwrite.h:291）。
    /// UINT32：1 = 禁用 DXVA（强制软解）。零拷贝路径显式写 0 表达意图（默认亦为 0），
    /// 软解兜底重开 SourceReader 时写 1 彻底关掉硬件路径，避免驱动半吊子回落。</summary>
    internal static readonly Guid MF_SOURCE_READER_DISABLE_DXVA = new(0xaa456cfd, 0x3943, 0x4a1e, 0xa7, 0x7d, 0x18, 0x38, 0xc0, 0xea, 0x2e, 0x35);

    /// <summary>MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING {0F81DA2C-B537-4672-A8B2-A681B17307A3}（mfreadwrite.h:296）。
    /// UINT32：允许 SourceReader 插入 Video Processor MFT 做格式/尺寸转换。
    /// 零拷贝路径**不要**开启：VPU 转换会把样本落到系统内存，破坏 DXGI 直通（仅软解兜底路径才考虑）。</summary>
    internal static readonly Guid MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING = new(0x0f81da2c, 0xb537, 0x4672, 0xa8, 0xb2, 0xa6, 0x81, 0xb1, 0x73, 0x07, 0xa3);

    /// <summary>MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING {FB394F3D-CCF1-42EE-BBB3-F9B845D5681D}（mfreadwrite.h:294）。
    /// UINT32：基础色彩转换开关。同样会破坏零拷贝，仅软解兜底路径可用。</summary>
    internal static readonly Guid MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING = new(0xfb394f3d, 0xccf1, 0x42ee, 0xbb, 0xb3, 0xf9, 0xb8, 0x45, 0xd5, 0x68, 0x1d);

    // MF_MT_FRAME_SIZE 编码：(width << 32) | height（UINT64）
    internal static ulong MakeFrameSize(int width, int height) => ((ulong)(uint)width << 32) | (uint)height;
}
