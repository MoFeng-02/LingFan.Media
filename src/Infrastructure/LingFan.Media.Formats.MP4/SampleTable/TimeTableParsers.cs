namespace LingFan.Media.Formats.MP4.SampleTable;

/// <summary>stts 单条 run：连续 SampleCount 个采样各占 SampleDelta 时间单位。</summary>
/// <param name="SampleCount">本 run 覆盖的采样数。</param>
/// <param name="SampleDelta">每采样时长（媒体 timescale 单位）。</param>
internal readonly record struct SttsEntry(uint SampleCount, uint SampleDelta);

/// <summary>ctts 单条 run：连续 SampleCount 个采样的 PTS-DTS 偏移。</summary>
/// <param name="SampleCount">本 run 覆盖的采样数。</param>
/// <param name="SampleOffset">合成偏移（v1 允许负值：B 帧 PTS 可小于 DTS）。</param>
internal readonly record struct CttsEntry(uint SampleCount, int SampleOffset);

/// <summary>stsc 单条 run：自 FirstChunk 起的若干 chunk 各含 SamplesPerChunk 个采样。</summary>
/// <param name="FirstChunk">起始 chunk 序号（1 起）。</param>
/// <param name="SamplesPerChunk">每 chunk 采样数。</param>
internal readonly record struct StscEntry(uint FirstChunk, uint SamplesPerChunk);

/// <summary>
/// 时间/映射类采样表解析（ISO/IEC 14496-12 第 8.6.1 节 stts、第 8.6.1.3 节 ctts、第 8.7.4 节 stsc）。
/// </summary>
/// <remarks>
/// 三表都是 entry_count + 定长 entry 数组的 run-length 形态，展开逻辑统一在
/// <see cref="SampleIndexBuilder"/>；本类只负责逐字段读出与基本值域校验。
/// </remarks>
internal static class TimeTableParsers
{
    /// <summary>解析 stts（解码时间步进表）。</summary>
    /// <param name="payload">stts box 载荷。</param>
    /// <exception cref="NotSupportedException">截断、空表、零时长 run 或声明条目数超出载荷。</exception>
    public static SttsEntry[] ParseStts(ReadOnlySpan<byte> payload)
    {
        var r = new Container.PayloadReader(payload);
        r.ReadFullBoxHeader();
        uint count = r.ReadU32();
        if (count == 0)
            throw new NotSupportedException("stts 为空表（无采样时间声明）。");
        // 此处必须先校验再分配，否则声明的 count 可触发任意大内存分配
        r.EnsureEntriesFit(count, 8);
        var entries = new SttsEntry[count];
        for (int i = 0; i < count; i++)
        {
            uint n = r.ReadU32();
            uint delta = r.ReadU32();
            if (n == 0 || delta == 0)
                throw new NotSupportedException($"stts 第 {i} 条 run 非法（count={n}, delta={delta}）。");
            entries[i] = new SttsEntry(n, delta);
        }
        return entries;
    }

    /// <summary>解析 ctts（合成偏移表；v1 的 offset 为有符号）。</summary>
    /// <param name="payload">ctts box 载荷。</param>
    /// <exception cref="NotSupportedException">截断、空 run 或声明条目数超出载荷。</exception>
    public static CttsEntry[] ParseCtts(ReadOnlySpan<byte> payload)
    {
        var r = new Container.PayloadReader(payload);
        byte version = r.ReadFullBoxHeader();
        uint count = r.ReadU32();
        // 此处必须先校验再分配，否则声明的 count 可触发任意大内存分配
        r.EnsureEntriesFit(count, 8);
        var entries = new CttsEntry[count];
        for (int i = 0; i < count; i++)
        {
            uint n = r.ReadU32();
            // v0 偏移无符号（读作 int 时大值域素材罕见）；v1 明确有符号（B 帧负偏移）
            int offset = version == 1 ? r.ReadI32() : (int)r.ReadU32();
            if (n == 0)
                throw new NotSupportedException($"ctts 第 {i} 条 run 采样数为 0。");
            entries[i] = new CttsEntry(n, offset);
        }
        return entries;
    }

    /// <summary>解析 stsc（采样->chunk 映射表）。</summary>
    /// <param name="payload">stsc box 载荷。</param>
    /// <exception cref="NotSupportedException">截断、空表、FirstChunk 非严格递增、首条非 1 或声明条目数超出载荷。</exception>
    public static StscEntry[] ParseStsc(ReadOnlySpan<byte> payload)
    {
        var r = new Container.PayloadReader(payload);
        r.ReadFullBoxHeader();
        uint count = r.ReadU32();
        if (count == 0)
            throw new NotSupportedException("stsc 为空表（无 chunk 映射声明）。");
        // 此处必须先校验再分配，否则声明的 count 可触发任意大内存分配
        r.EnsureEntriesFit(count, 12);
        var entries = new StscEntry[count];
        uint prevFirst = 0;
        for (int i = 0; i < count; i++)
        {
            uint first = r.ReadU32();
            uint perChunk = r.ReadU32();
            uint descriptionIndex = r.ReadU32();
            if (descriptionIndex != 1)
                throw new NotSupportedException($"stsc 第 {i} 条 run 引用不支持的 sample description {descriptionIndex}。");
            if (first == 0 || first <= prevFirst || perChunk == 0)
                throw new NotSupportedException($"stsc 第 {i} 条 run 非法（first={first}, perChunk={perChunk}）。");
            entries[i] = new StscEntry(first, perChunk);
            prevFirst = first;
        }
        // 首条 run 必须自 chunk 1 起：否则「按 chunk 总数展开」与「逐 chunk 展开」两个口径不一致，
        // 索引构建期会越界读取时间表。
        if (entries[0].FirstChunk != 1)
            throw new NotSupportedException(
                $"stsc 首条 FirstChunk 为 {entries[0].FirstChunk}（须为 1）：chunk 区间划分与展开口径不一致。");
        return entries;
    }
}