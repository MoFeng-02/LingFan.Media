namespace LingFan.Media.Formats.MP4.SampleTable;

/// <summary>单个采样的完整交付描述（采样表交叉展开后的统一索引条目）。</summary>
/// <param name="FileOffset">采样首字节的绝对文件偏移。</param>
/// <param name="Size">采样字节数。</param>
/// <param name="Dts">解码时间戳（媒体 timescale 单位）。</param>
/// <param name="Pts">呈现时间戳（DTS + ctts 偏移，媒体 timescale 单位）。</param>
/// <param name="Duration">采样时长（媒体 timescale 单位，来自 stts）。</param>
/// <param name="IsSync">是否同步采样（可独立解码；无 stss 时全部为 true）。</param>
internal readonly record struct SampleEntry(
    long FileOffset, uint Size, long Dts, long Pts, uint Duration, bool IsSync);

/// <summary>
/// 采样统一索引：按解码序存放全部 <see cref="SampleEntry"/>，供顺序读取与关键帧定位。
/// </summary>
/// <remarks>
/// 由 <see cref="SampleIndexBuilder"/> 交叉展开 stts/ctts/stsc/stsz/stco 生成并经一致性校验；
/// 构造后只读。Seek 语义：目标时间之前最近的同步采样（含等于）。
/// </remarks>
internal sealed class SampleIndex
{
    private readonly SampleEntry[] _entries;
    private readonly int[] _syncIndices;

    /// <summary>以展开产物构造。</summary>
    /// <param name="entries">解码序采样数组（非空）。</param>
    /// <param name="syncIndices">同步采样在 entries 中的下标（升序，非空）。</param>
    public SampleIndex(SampleEntry[] entries, int[] syncIndices)
    {
        _entries = entries;
        _syncIndices = syncIndices;
    }

    /// <summary>采样总数。</summary>
    public int Count => _entries.Length;

    /// <summary>按下标取采样（解码序）。</summary>
    /// <param name="index">0 起下标。</param>
    public SampleEntry this[int index] => _entries[index];

    /// <summary>找目标呈现时间之前（含等于）最近同步采样的下标；目标早于首个同步采样时返回首个。</summary>
    /// <param name="pts">目标呈现时间（媒体 timescale 单位）。</param>
    public int FindSeekTarget(long pts)
    {
        // 二分：最后一个 Pts <= 目标 的同步采样
        int lo = 0, hi = _syncIndices.Length - 1, best = 0;
        while (lo <= hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (_entries[_syncIndices[mid]].Pts <= pts)
            {
                best = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return _syncIndices[best];
    }
}