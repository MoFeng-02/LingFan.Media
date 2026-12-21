using System.Buffers.Binary;

namespace LingFan.Media.TestSupport;

/// <summary>
/// FullBox 载荷字节构造器：按 ISO/IEC 14496-12 的大端字段序逐段追加。
/// </summary>
/// <remarks>
/// <para>构造即写入完整的 version(8)+flags(24) 四字节头，避免调用方漏写 flags
/// 导致后续字段整体错位、把用例失败误判为解析器缺陷。</para>
/// <para>测试用例直接以字节为输入，不经过任何生产代码路径构造载荷，
/// 否则被测解析器与构造器共享同一处错误时用例会同时通过。</para>
/// </remarks>
public sealed class FullBoxPayload
{
    private readonly List<byte> _bytes = new();

    /// <summary>以指定 version 起始，flags 恒 0。</summary>
    /// <param name="version">FullBox version。</param>
    public FullBoxPayload(byte version = 0)
    {
        _bytes.Add(version);
        _bytes.Add(0);
        _bytes.Add(0);
        _bytes.Add(0);
    }

    /// <summary>追加 2 字节大端无符号。</summary>
    /// <param name="value">待写入值。</param>
    /// <returns>自身，便于链式调用。</returns>
    public FullBoxPayload U16(ushort value)
    {
        Span<byte> buffer = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(buffer, value);
        _bytes.AddRange(buffer.ToArray());
        return this;
    }

    /// <summary>追加 4 字节大端无符号。</summary>
    /// <param name="value">待写入值。</param>
    /// <returns>自身，便于链式调用。</returns>
    public FullBoxPayload U32(uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buffer, value);
        _bytes.AddRange(buffer.ToArray());
        return this;
    }

    /// <summary>追加 4 字节大端有符号。</summary>
    /// <param name="value">待写入值。</param>
    /// <returns>自身，便于链式调用。</returns>
    public FullBoxPayload I32(int value) => U32(unchecked((uint)value));

    /// <summary>追加 8 字节大端有符号。</summary>
    /// <param name="value">待写入值。</param>
    /// <returns>自身，便于链式调用。</returns>
    public FullBoxPayload I64(long value) => U64(unchecked((ulong)value));

    /// <summary>追加 8 字节大端无符号。</summary>
    /// <param name="value">待写入值。</param>
    /// <returns>自身，便于链式调用。</returns>
    public FullBoxPayload U64(ulong value)
    {
        Span<byte> buffer = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(buffer, value);
        _bytes.AddRange(buffer.ToArray());
        return this;
    }

    /// <summary>追加原始字节。</summary>
    /// <param name="bytes">待追加字节。</param>
    /// <returns>自身，便于链式调用。</returns>
    public FullBoxPayload Raw(params byte[] bytes)
    {
        _bytes.AddRange(bytes);
        return this;
    }

    /// <summary>取最终字节数组。</summary>
    /// <returns>载荷字节。</returns>
    public byte[] ToArray() => _bytes.ToArray();
}
