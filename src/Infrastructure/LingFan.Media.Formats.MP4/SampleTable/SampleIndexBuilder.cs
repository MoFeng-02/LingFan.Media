namespace LingFan.Media.Formats.MP4.SampleTable;

/// <summary>
/// 采样表交叉展开与一致性校验：sttsxcttsxstscxstszxstco -> <see cref="SampleIndex"/>。
/// </summary>
/// <remarks>
/// <para><b>校验先行（fail-closed）</b>：stts 采样总数 = ctts 覆盖数（存在时）= stsz 条目数
/// = stsc 按 chunk 数展开总数；任一不等即显式拒绝——采样表间不一致会静默错位，
/// 错位后每包字节与时间戳全错但流程「能跑」，必须在索引构建期拦住。</para>
/// <para>展开顺序即解码序：DTS 自 0 累加 stts delta；chunk 内采样文件偏移连续累加 stsz。</para>
/// </remarks>
internal static class SampleIndexBuilder
{
    /// <summary>单采样字节数上界（256 MiB；流长度已知时取两者较小值）。</summary>
    private const long MaxSampleBytes = 256L * 1024 * 1024;

    /// <summary>交叉校验并展开为统一索引。</summary>
    /// <param name="stts">解码时间步进表（必需）。</param>
    /// <param name="ctts">合成偏移表（可为 null：PTS=DTS）。</param>
    /// <param name="stsc">采样->chunk 映射（必需）。</param>
    /// <param name="sizes">stsz 展开的逐采样大小（必需）。</param>
    /// <param name="chunkOffsets">stco/co64 chunk 偏移（必需）。</param>
    /// <param name="syncNumbers">stss 同步采样序号（1 起；null=全部同步）。</param>
    /// <param name="streamLength">媒体流长度（字节）；未知为 -1，用于给采样大小与 chunk 偏移定上界。</param>
    /// <exception cref="NotSupportedException">表间数量不一致、映射越界、同步序号越界或声明值超出流长度上界。</exception>
    public static SampleIndex Build(
        SttsEntry[] stts, CttsEntry[]? ctts, StscEntry[] stsc,
        uint[] sizes, ulong[] chunkOffsets, uint[]? syncNumbers,
        long streamLength = -1)
    {
        long sttsTotal = 0;
        foreach (var e in stts) sttsTotal += e.SampleCount;
        int sampleCount = sizes.Length;
        if (sttsTotal != sampleCount)
            throw new NotSupportedException($"采样表不一致：stts 总数 {sttsTotal} != stsz 条目数 {sampleCount}。");
        if (ctts != null)
        {
            long cttsTotal = 0;
            foreach (var e in ctts) cttsTotal += e.SampleCount;
            if (cttsTotal != sampleCount)
                throw new NotSupportedException($"采样表不一致：ctts 总数 {cttsTotal} != stsz 条目数 {sampleCount}。");
        }
        long stscTotal = ExpandStscTotal(stsc, chunkOffsets.Length);
        if (stscTotal != sampleCount)
            throw new NotSupportedException($"采样表不一致：stsc 展开总数 {stscTotal} != stsz 条目数 {sampleCount}。");

        // 采样大小与 chunk 偏移的声明值不可信：越界值会让读取期租借/定位失败或读到流之外，
        // 此处必须先按流长度定上界再展开。
        long maxSampleBytes = streamLength >= 0 ? Math.Min(streamLength, MaxSampleBytes) : MaxSampleBytes;
        foreach (uint size in sizes)
        {
            if (size > maxSampleBytes)
                throw new NotSupportedException($"采样大小 {size} 超出上界 {maxSampleBytes}（声明值不可信）。");
        }
        long maxChunkOffset = streamLength >= 0 ? streamLength : long.MaxValue;
        foreach (ulong offset in chunkOffsets)
        {
            if (offset > (ulong)maxChunkOffset)
                throw new NotSupportedException($"chunk 偏移 {offset} 超出上界 {maxChunkOffset}（声明值不可信）。");
        }

        var entries = new SampleEntry[sampleCount];
        var syncFlags = BuildSyncFlags(syncNumbers, sampleCount);

        int sample = 0;
        int sttsRun = 0, sttsUsed = 0;
        int cttsRun = 0, cttsUsed = 0;
        long dts = 0;
        int stscRun = 0;
        for (int chunk = 0; chunk < chunkOffsets.Length; chunk++)
        {
            // 推进 stsc run：FirstChunk 为 1 起，最后一条 run 覆盖到表尾
            while (stscRun + 1 < stsc.Length && stsc[stscRun + 1].FirstChunk <= chunk + 1)
                stscRun++;
            int perChunk = (int)stsc[stscRun].SamplesPerChunk;
            long offset = (long)chunkOffsets[chunk];
            for (int i = 0; i < perChunk; i++, sample++)
            {
                uint delta = stts[sttsRun].SampleDelta;
                int composition = ctts == null ? 0 : ctts[cttsRun].SampleOffset;
                entries[sample] = new SampleEntry(offset, sizes[sample], dts, dts + composition, delta, syncFlags[sample]);
                offset += sizes[sample];
                dts += delta;
                if (++sttsUsed == stts[sttsRun].SampleCount) { sttsRun++; sttsUsed = 0; }
                if (ctts != null && ++cttsUsed == ctts[cttsRun].SampleCount) { cttsRun++; cttsUsed = 0; }
            }
        }
        var syncIndices = CollectSyncIndices(entries);
        return new SampleIndex(entries, syncIndices);
    }

    /// <summary>stsc run 按 chunk 总数展开的采样总数（校验用，不建索引）。</summary>
    private static long ExpandStscTotal(StscEntry[] stsc, int chunkCount)
    {
        long total = 0;
        for (int i = 0; i < stsc.Length; i++)
        {
            long first = stsc[i].FirstChunk;
            long last = i + 1 < stsc.Length ? stsc[i + 1].FirstChunk - 1 : chunkCount;
            if (first > chunkCount)
                throw new NotSupportedException($"stsc FirstChunk {first} 超出 chunk 总数 {chunkCount}。");
            total += (last - first + 1) * stsc[i].SamplesPerChunk;
        }
        return total;
    }

    /// <summary>stss 序号 -> 逐采样同步标志（null=全同步；序号越界拒绝）。</summary>
    private static bool[] BuildSyncFlags(uint[]? syncNumbers, int sampleCount)
    {
        var flags = new bool[sampleCount];
        if (syncNumbers == null)
        {
            Array.Fill(flags, true);
            return flags;
        }
        foreach (uint n in syncNumbers)
        {
            if (n > sampleCount)
                throw new NotSupportedException($"stss 序号 {n} 超出采样总数 {sampleCount}。");
            flags[n - 1] = true;
        }
        return flags;
    }

    /// <summary>收集同步采样下标（升序；空集拒绝——不可定位的轨道不该有索引）。</summary>
    private static int[] CollectSyncIndices(SampleEntry[] entries)
    {
        var list = new List<int>();
        for (int i = 0; i < entries.Length; i++)
            if (entries[i].IsSync) list.Add(i);
        if (list.Count == 0)
            throw new NotSupportedException("轨道无任何同步采样（无法定位）。");
        return list.ToArray();
    }
}