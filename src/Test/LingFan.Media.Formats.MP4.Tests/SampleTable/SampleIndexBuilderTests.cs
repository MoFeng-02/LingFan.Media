using AwesomeAssertions;
using LingFan.Media.Formats.MP4.SampleTable;
using LingFan.Media.TestSupport;

namespace LingFan.Media.Formats.MP4.Tests;

/// <summary>
/// <see cref="SampleIndexBuilder"/> 的交叉展开与一致性校验语义。
/// </summary>
/// <remarks>
/// 采样表间数量不一致会让每包字节与时间戳静默错位（流程仍「能跑」），
/// 因此本类用例的重点是「不一致必须当场抛」而不是「能跑出结果」。
/// </remarks>
public sealed class SampleIndexBuilderTests
{
    private static SttsEntry[] Stts4Samples() => [new SttsEntry(4, 1000)];

    private static uint[] Sizes100Each() => [100u, 100u, 100u, 100u];

    private static StscEntry[] TwoChunksOfTwo() => [new StscEntry(1, 2)];

    private static ulong[] ChunkOffsets() => [1000UL, 5000UL];

    /// <summary>四张表一致时应展开出逐采样偏移、DTS 与时长。</summary>
    [Fact]
    public void Build_ConsistentTables_ProducesSequentialIndex()
    {
        SampleIndex index = SampleIndexBuilder.Build(
            Stts4Samples(), null, TwoChunksOfTwo(), Sizes100Each(), ChunkOffsets(), null);

        index.Count.Should().Be(4);

        // chunk 内偏移按 stsz 连续累加；chunk 之间跳到 stco 声明的绝对偏移
        index[0].FileOffset.Should().Be(1000);
        index[1].FileOffset.Should().Be(1100);
        index[2].FileOffset.Should().Be(5000);
        index[3].FileOffset.Should().Be(5100);

        // DTS 自 0 按 stts delta 累加；无 ctts 时 PTS == DTS
        index[0].Dts.Should().Be(0);
        index[1].Dts.Should().Be(1000);
        index[3].Dts.Should().Be(3000);
        index[3].Pts.Should().Be(3000);

        index[0].Duration.Should().Be(1000);
        index[0].Size.Should().Be(100);
    }

    /// <summary>ctts 偏移应叠加到 PTS 而不影响 DTS。</summary>
    [Fact]
    public void Build_WithCtts_ShiftsPtsOnly()
    {
        CttsEntry[] ctts = [new CttsEntry(4, 500)];

        SampleIndex index = SampleIndexBuilder.Build(
            Stts4Samples(), ctts, TwoChunksOfTwo(), Sizes100Each(), ChunkOffsets(), null);

        index[0].Dts.Should().Be(0);
        index[0].Pts.Should().Be(500);
        index[2].Dts.Should().Be(2000);
        index[2].Pts.Should().Be(2500);
    }

    /// <summary>stts 采样总数与 stsz 条目数不符时必须拒绝。</summary>
    [Fact]
    public void Build_SttsTotalMismatch_Throws()
    {
        SttsEntry[] stts = [new SttsEntry(3, 1000)];

        Action act = () => SampleIndexBuilder.Build(
            stts, null, TwoChunksOfTwo(), Sizes100Each(), ChunkOffsets(), null);

        act.Should().Throw<NotSupportedException>().WithMessage("*stts 总数 3 != stsz 条目数 4*");
    }

    /// <summary>ctts 覆盖数与 stsz 条目数不符时必须拒绝。</summary>
    [Fact]
    public void Build_CttsTotalMismatch_Throws()
    {
        CttsEntry[] ctts = [new CttsEntry(2, 0)];

        Action act = () => SampleIndexBuilder.Build(
            Stts4Samples(), ctts, TwoChunksOfTwo(), Sizes100Each(), ChunkOffsets(), null);

        act.Should().Throw<NotSupportedException>().WithMessage("*ctts 总数 2 != stsz 条目数 4*");
    }

    /// <summary>stsc 按 chunk 展开的采样总数与 stsz 条目数不符时必须拒绝。</summary>
    [Fact]
    public void Build_StscTotalMismatch_Throws()
    {
        StscEntry[] stsc = [new StscEntry(1, 1)];  // 2 个 chunk 各 1 采样 = 2

        Action act = () => SampleIndexBuilder.Build(
            Stts4Samples(), null, stsc, Sizes100Each(), ChunkOffsets(), null);

        act.Should().Throw<NotSupportedException>().WithMessage("*stsc 展开总数 2 != stsz 条目数 4*");
    }

    /// <summary>stsc FirstChunk 超出 chunk 总数时必须拒绝。</summary>
    [Fact]
    public void Build_StscFirstChunkBeyondChunkCount_Throws()
    {
        StscEntry[] stsc = [new StscEntry(1, 2), new StscEntry(9, 2)];

        Action act = () => SampleIndexBuilder.Build(
            Stts4Samples(), null, stsc, Sizes100Each(), ChunkOffsets(), null);

        act.Should().Throw<NotSupportedException>().WithMessage("*FirstChunk 9 超出 chunk 总数 2*");
    }

    /// <summary>提供 stss 时只有列出的采样标为同步。</summary>
    [Fact]
    public void Build_WithSyncNumbers_MarksOnlyListedSamples()
    {
        SampleIndex index = SampleIndexBuilder.Build(
            Stts4Samples(), null, TwoChunksOfTwo(), Sizes100Each(), ChunkOffsets(), [1u, 3u]);

        index[0].IsSync.Should().BeTrue();
        index[1].IsSync.Should().BeFalse();
        index[2].IsSync.Should().BeTrue();
        index[3].IsSync.Should().BeFalse();
    }

    /// <summary>stss 为 null 表示全部采样可独立解码。</summary>
    [Fact]
    public void Build_NullSyncNumbers_MarksAllSync()
    {
        SampleIndex index = SampleIndexBuilder.Build(
            Stts4Samples(), null, TwoChunksOfTwo(), Sizes100Each(), ChunkOffsets(), null);

        index[0].IsSync.Should().BeTrue();
        index[3].IsSync.Should().BeTrue();
    }

    /// <summary>stss 序号超出采样总数时必须拒绝。</summary>
    [Fact]
    public void Build_SyncNumberOutOfRange_Throws()
    {
        Action act = () => SampleIndexBuilder.Build(
            Stts4Samples(), null, TwoChunksOfTwo(), Sizes100Each(), ChunkOffsets(), [9u]);

        act.Should().Throw<NotSupportedException>().WithMessage("*stss 序号 9 超出采样总数 4*");
    }

    /// <summary>一个同步采样都没有的轨道无法定位，必须拒绝。</summary>
    [Fact]
    public void Build_NoSyncSamples_Throws()
    {
        Action act = () => SampleIndexBuilder.Build(
            Stts4Samples(), null, TwoChunksOfTwo(), Sizes100Each(), ChunkOffsets(), []);

        act.Should().Throw<NotSupportedException>().WithMessage("*轨道无任何同步采样*");
    }

    /// <summary>FindSeekTarget 应返回目标时间之前最近的同步采样。</summary>
    [Fact]
    public void FindSeekTarget_ReturnsNearestSyncBeforeTarget()
    {
        SampleIndex index = SampleIndexBuilder.Build(
            Stts4Samples(), null, TwoChunksOfTwo(), Sizes100Each(), ChunkOffsets(), [1u, 3u]);

        // 同步采样为下标 0（Pts 0）与下标 2（Pts 2000）
        index.FindSeekTarget(2500).Should().Be(2);
        index.FindSeekTarget(2000).Should().Be(2);
        index.FindSeekTarget(1999).Should().Be(0);
        index.FindSeekTarget(0).Should().Be(0);
    }

    /// <summary>目标时间早于首个同步采样时应返回首个同步采样而非越界。</summary>
    [Fact]
    public void FindSeekTarget_BeforeFirstSync_ReturnsFirstSync()
    {
        SampleIndex index = SampleIndexBuilder.Build(
            Stts4Samples(), null, TwoChunksOfTwo(), Sizes100Each(), ChunkOffsets(), [3u]);

        // 唯一同步采样是下标 2（Pts 2000）；更早的目标只能落到它
        index.FindSeekTarget(0).Should().Be(2);
    }
}
