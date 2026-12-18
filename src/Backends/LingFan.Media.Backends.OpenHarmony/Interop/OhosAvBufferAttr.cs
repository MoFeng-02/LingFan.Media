namespace LingFan.Media.Backends.OpenHarmony.Interop;

/// <summary>
/// AVCodec 缓冲属性（OH_AVCodecBufferAttr，布局来自 NDK native_avbuffer_info.h）。
/// </summary>
/// <remarks>
/// 字段顺序与原生结构一致：int64 pts（微秒）、int32 size、int32 offset、uint32 flags。
/// C 布局含尾部对齐填充（sizeof=24，8 字节对齐）；显式 Size=24 保证 blittable 封送与原生 ABI 一致。
/// </remarks>
[StructLayout(LayoutKind.Sequential, Size = 24)]
internal struct OhosAvBufferAttr
{
    /// <summary>呈现时间戳（微秒）。</summary>
    public long Pts;

    /// <summary>有效数据字节数。</summary>
    public int Size;

    /// <summary>有效数据在缓冲内的起始偏移。</summary>
    public int Offset;

    /// <summary>标志位组合（见 <see cref="OhosAvBufferFlags"/>）。</summary>
    public uint Flags;
}

/// <summary>
/// AVCodec 缓冲标志（OH_AVCodecBufferFlags，取值来自 NDK native_avbuffer_info.h）。
/// </summary>
[Flags]
internal enum OhosAvBufferFlags : uint
{
    /// <summary>无标志。</summary>
    None = 0,

    /// <summary>流结束。</summary>
    Eos = 1 << 0,

    /// <summary>同步帧（关键帧）。</summary>
    SyncFrame = 1 << 1,

    /// <summary>不完整帧。</summary>
    IncompleteFrame = 1 << 2,

    /// <summary>编解码器配置数据（csd，如 SPS/PPS）。</summary>
    CodecData = 1 << 3,

    /// <summary>可丢弃帧。</summary>
    Discard = 1 << 4,

    /// <summary>非参考帧。</summary>
    Disposable = 1 << 5,
}