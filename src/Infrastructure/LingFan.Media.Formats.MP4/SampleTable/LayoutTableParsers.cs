namespace LingFan.Media.Formats.MP4.SampleTable;

/// <summary>
/// 布局类采样表解析（ISO/IEC 14496-12 第 8.7.3 节 stsz、第 8.7.5 节 stco/co64、第 8.6.2 节 stss）。
/// </summary>
internal static class LayoutTableParsers
{
    /// <summary>恒定形态 stsz 的采样数上界（16777216；正常轨道远小于此）。</summary>
    /// <remarks>恒定形态不读表体，count 无载荷可交叉校验，必须以此上界拦住超大分配。</remarks>
    private const uint MaxUniformSampleCount = 1u << 24;

    /// <summary>解析 stsz（采样大小表：sample_size!=0 恒定，否则逐采样变长）。</summary>
    /// <param name="payload">stsz box 载荷。</param>
    /// <returns>长度=采样总数的逐采样大小数组（恒定形态展开）。</returns>
    /// <exception cref="NotSupportedException">截断、采样数为 0、声明条目数超出载荷或变长表含 0 大小。</exception>
    public static uint[] ParseStsz(ReadOnlySpan<byte> payload)
    {
        var r = new Container.PayloadReader(payload);
        r.ReadFullBoxHeader();
        uint uniformSize = r.ReadU32();
        uint count = r.ReadU32();
        if (count == 0)
            throw new NotSupportedException("stsz 采样数为 0（空轨道）。");
        // 此处必须先校验再分配，否则恶意 count 可触发任意大内存分配
        if (uniformSize != 0)
        {
            if (count > MaxUniformSampleCount)
                throw new NotSupportedException(
                    $"stsz 恒定形态采样数 {count} 超出上界 {MaxUniformSampleCount}（声明值不可信）。");
        }
        else
        {
            r.EnsureEntriesFit(count, 4);
        }
        var sizes = new uint[count];
        if (uniformSize != 0)
        {
            Array.Fill(sizes, uniformSize);
            return sizes;
        }
        for (int i = 0; i < count; i++)
        {
            uint size = r.ReadU32();
            if (size == 0)
                throw new NotSupportedException($"stsz 第 {i} 个采样大小为 0（损坏的大小表）。");
            sizes[i] = size;
        }
        return sizes;
    }

    /// <summary>解析 stco（32 位 chunk 偏移表）。</summary>
    /// <param name="payload">stco box 载荷。</param>
    /// <exception cref="NotSupportedException">截断、空表或声明条目数超出载荷。</exception>
    public static ulong[] ParseStco(ReadOnlySpan<byte> payload)
    {
        var r = new Container.PayloadReader(payload);
        r.ReadFullBoxHeader();
        uint count = r.ReadU32();
        if (count == 0)
            throw new NotSupportedException("stco 为空表（无 chunk 偏移）。");
        // 此处必须先校验再分配，否则恶意 count 可触发任意大内存分配
        r.EnsureEntriesFit(count, 4);
        var offsets = new ulong[count];
        for (int i = 0; i < count; i++) offsets[i] = r.ReadU32();
        return offsets;
    }

    /// <summary>解析 co64（64 位 chunk 偏移表，与 stco 二选一）。</summary>
    /// <param name="payload">co64 box 载荷。</param>
    /// <exception cref="NotSupportedException">截断、空表或声明条目数超出载荷。</exception>
    public static ulong[] ParseCo64(ReadOnlySpan<byte> payload)
    {
        var r = new Container.PayloadReader(payload);
        r.ReadFullBoxHeader();
        uint count = r.ReadU32();
        if (count == 0)
            throw new NotSupportedException("co64 为空表（无 chunk 偏移）。");
        // 此处必须先校验再分配，否则恶意 count 可触发任意大内存分配
        r.EnsureEntriesFit(count, 8);
        var offsets = new ulong[count];
        for (int i = 0; i < count; i++) offsets[i] = r.ReadU64();
        return offsets;
    }

    /// <summary>解析 stss（同步采样表；1 起的采样序号，须严格递增）。</summary>
    /// <param name="payload">stss box 载荷。</param>
    /// <returns>关键帧采样序号数组；表缺失时调用方以「全部关键帧」语义处理（不走本方法）。</returns>
    /// <exception cref="NotSupportedException">截断、空表、声明条目数超出载荷或序号非严格递增。</exception>
    public static uint[] ParseStss(ReadOnlySpan<byte> payload)
    {
        var r = new Container.PayloadReader(payload);
        r.ReadFullBoxHeader();
        uint count = r.ReadU32();
        if (count == 0)
            throw new NotSupportedException("stss 为空表（无任何同步采样声明）。");
        // 此处必须先校验再分配，否则恶意 count 可触发任意大内存分配
        r.EnsureEntriesFit(count, 4);
        var numbers = new uint[count];
        uint prev = 0;
        for (int i = 0; i < count; i++)
        {
            uint n = r.ReadU32();
            if (n == 0 || n <= prev)
                throw new NotSupportedException($"stss 第 {i} 条序号非法（n={n}, prev={prev}）。");
            numbers[i] = n;
            prev = n;
        }
        return numbers;
    }
}