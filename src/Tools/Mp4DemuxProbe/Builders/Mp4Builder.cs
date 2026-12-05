using System.Buffers.Binary;
using System.Text;

namespace Mp4DemuxProbe;

/// <summary>
/// 合成 ISO BMFF 文件写入器：按规范字节布局拼装 box，供离线判据构造合法/损坏形态。
/// </summary>
/// <remarks>
/// 只服务测试：大端写入 + box 嵌套；字段值由用例显式给出（期望真值在用例中独立声明，
/// 不与被测实现共享推导逻辑）。
/// </remarks>
internal sealed class Mp4Builder
{
    private readonly List<byte> _bytes = new();

    /// <summary>当前字节数。</summary>
    public int Length => _bytes.Count;

    /// <summary>产出文件字节。</summary>
    public byte[] ToArray() => _bytes.ToArray();

    /// <summary>写大端 u32。</summary>
    /// <param name="v">值。</param>
    public Mp4Builder U32(uint v)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, v);
        _bytes.AddRange(b.ToArray());
        return this;
    }

    /// <summary>写大端 u64。</summary>
    /// <param name="v">值。</param>
    public Mp4Builder U64(ulong v)
    {
        Span<byte> b = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(b, v);
        _bytes.AddRange(b.ToArray());
        return this;
    }

    /// <summary>写大端 u16。</summary>
    /// <param name="v">值。</param>
    public Mp4Builder U16(ushort v)
    {
        Span<byte> b = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(b, v);
        _bytes.AddRange(b.ToArray());
        return this;
    }

    /// <summary>写单字节。</summary>
    /// <param name="v">值。</param>
    public Mp4Builder U8(byte v) { _bytes.Add(v); return this; }

    /// <summary>写 ASCII FourCC（4 字符）。</summary>
    /// <param name="s">4 字符标识。</param>
    public Mp4Builder FourCC(string s)
    {
        _bytes.AddRange(Encoding.ASCII.GetBytes(s));
        return this;
    }

    /// <summary>写 n 个零字节。</summary>
    /// <param name="n">字节数。</param>
    public Mp4Builder Zeros(int n)
    {
        for (int i = 0; i < n; i++) _bytes.Add(0);
        return this;
    }

    /// <summary>写任意字节。</summary>
    /// <param name="data">字节。</param>
    public Mp4Builder Raw(byte[] data) { _bytes.AddRange(data); return this; }

    /// <summary>写 FullBox 头（version + 24bit flags=0）。</summary>
    /// <param name="version">FullBox version。</param>
    public Mp4Builder FullBox(byte version) => U8(version).Zeros(3);

    /// <summary>写完整 box：size + type + 载荷（size 自动计算）。</summary>
    /// <param name="type">FourCC 类型名。</param>
    /// <param name="payload">载荷构造回调。</param>
    public Mp4Builder Box(string type, Action<Mp4Builder> payload)
    {
        var inner = new Mp4Builder();
        payload(inner);
        U32((uint)(inner.Length + 8));
        FourCC(type);
        _bytes.AddRange(inner.ToArray());
        return this;
    }

    /// <summary>写 largesize box（size==1 + 64 位完整长度）。</summary>
    /// <param name="type">FourCC 类型名。</param>
    /// <param name="payload">载荷构造回调。</param>
    public Mp4Builder LargeBox(string type, Action<Mp4Builder> payload)
    {
        var inner = new Mp4Builder();
        payload(inner);
        U32(1);
        FourCC(type);
        U64((ulong)(inner.Length + 16));
        _bytes.AddRange(inner.ToArray());
        return this;
    }
}