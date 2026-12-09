using System.Buffers.Binary;

namespace LingFan.Media.Formats.MP4.Container;

/// <summary>
/// FullBox 载荷顺序读取器（大端）：version(8)+flags(24) 头由 <see cref="ReadFullBoxHeader"/> 消费。
/// </summary>
/// <remarks>
/// <para>只读 <see cref="ReadOnlySpan{T}"/>，越界即抛 <see cref="NotSupportedException"/>
/// （截断/损坏的 box 不静默补零）。纯内存操作，无 I/O。</para>
/// <para>ISO BMFF 多字节字段一律大端（网络字节序）。</para>
/// </remarks>
internal ref struct PayloadReader
{
    private readonly ReadOnlySpan<byte> _data;
    private int _pos;

    /// <summary>以 box 载荷构造（位置从 0 起）。</summary>
    /// <param name="payload">box 载荷字节。</param>
    public PayloadReader(ReadOnlySpan<byte> payload)
    {
        _data = payload;
        _pos = 0;
    }

    /// <summary>剩余未读字节数。</summary>
    public int Remaining => _data.Length - _pos;

    /// <summary>当前读取位置（字节）。</summary>
    public int Position => _pos;

    /// <summary>校验 box 声明的条目数在剩余载荷内可读完（分配数组前调用）。</summary>
    /// <param name="count">box 声明的条目数。</param>
    /// <param name="entryBytes">每条目字节数。</param>
    /// <exception cref="NotSupportedException">声明条目数超出剩余字节（截断或损坏）。</exception>
    public void EnsureEntriesFit(uint count, int entryBytes)
    {
        // 此处必须先校验再分配，否则声明的 count 可触发任意大内存分配
        if ((long)count * entryBytes > Remaining)
            throw new NotSupportedException(
                $"声明 {count} 条目（每条 {entryBytes} 字节）超出载荷剩余 {Remaining} 字节（越界）：截断或损坏。");
    }

    /// <summary>读取 FullBox 的 version+flags 头（4 字节），返回 version。</summary>
    /// <returns>version（0 或 1，决定后续时间/时长字段位宽）。</returns>
    public byte ReadFullBoxHeader()
    {
        byte version = ReadU8();
        Skip(3); // flags：本实现消费的 box 均不依赖 flags 位
        return version;
    }

    /// <summary>读 1 字节无符号。</summary>
    public byte ReadU8()
    {
        Ensure(1);
        return _data[_pos++];
    }

    /// <summary>读 2 字节大端无符号。</summary>
    public ushort ReadU16()
    {
        Ensure(2);
        ushort v = BinaryPrimitives.ReadUInt16BigEndian(_data[_pos..]);
        _pos += 2;
        return v;
    }

    /// <summary>读 4 字节大端无符号。</summary>
    public uint ReadU32()
    {
        Ensure(4);
        uint v = BinaryPrimitives.ReadUInt32BigEndian(_data[_pos..]);
        _pos += 4;
        return v;
    }

    /// <summary>读 8 字节大端无符号。</summary>
    public ulong ReadU64()
    {
        Ensure(8);
        ulong v = BinaryPrimitives.ReadUInt64BigEndian(_data[_pos..]);
        _pos += 8;
        return v;
    }

    /// <summary>读 4 字节大端有符号（ctts v1 负偏移 / elst media_time 用）。</summary>
    public int ReadI32() => (int)ReadU32();

    /// <summary>读 8 字节大端有符号。</summary>
    public long ReadI64() => (long)ReadU64();

    /// <summary>按 FullBox version 读时间/时长字段：v1 为 64 位，否则 32 位。</summary>
    /// <param name="version">FullBox version。</param>
    public ulong ReadVersionedTime(byte version) => version == 1 ? ReadU64() : ReadU32();

    /// <summary>读 4 字节 FourCC（大端 uint，对照 <see cref="BoxTypes"/>）。</summary>
    public uint ReadFourCC() => ReadU32();

    /// <summary>跳过 n 字节。</summary>
    /// <param name="n">字节数（非负）。</param>
    public void Skip(int n)
    {
        Ensure(n);
        _pos += n;
    }

    /// <summary>取 n 字节的只读切片并前进。</summary>
    /// <param name="n">字节数（非负）。</param>
    public ReadOnlySpan<byte> ReadSpan(int n)
    {
        Ensure(n);
        var s = _data.Slice(_pos, n);
        _pos += n;
        return s;
    }

    private void Ensure(int n)
    {
        if (n < 0 || _pos + n > _data.Length)
            throw new NotSupportedException($"box 载荷读取越界（pos={_pos}, need={n}, len={_data.Length}）：截断或损坏。");
    }
}