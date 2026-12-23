using AwesomeAssertions;
using LingFan.Media.Formats.MP4.SampleTable;
using LingFan.Media.TestSupport;

namespace LingFan.Media.Formats.MP4.Tests;

/// <summary>
/// <see cref="TimeTableParsers"/> 的字节级解析语义：正常读出、边界值域、损坏拒绝。
/// </summary>
/// <remarks>
/// 三条表解析器的共同契约是「读不出就抛 NotSupportedException，不静默补零」；
/// 用例按此契约逐个字段核对，断言比较的是完整 record 值而非单个字段。
/// </remarks>
public sealed class TimeTableParsersTests
{
    /// <summary>stts 单条 run 应原样读出采样数与时长。</summary>
    [Fact]
    public void ParseStts_SingleRun_ReturnsEntry()
    {
        byte[] payload = new FullBoxPayload()
            .U32(1)          // entry_count
            .U32(3)          // sample_count
            .U32(1000)       // sample_delta
            .ToArray();

        SttsEntry[] entries = TimeTableParsers.ParseStts(payload);

        entries.Should().ContainSingle();
        entries[0].Should().Be(new SttsEntry(3, 1000));
    }

    /// <summary>stts 多条 run 应按文件顺序保留。</summary>
    [Fact]
    public void ParseStts_MultipleRuns_PreservesOrder()
    {
        byte[] payload = new FullBoxPayload()
            .U32(2)
            .U32(1).U32(1000)
            .U32(2).U32(2000)
            .ToArray();

        SttsEntry[] entries = TimeTableParsers.ParseStts(payload);

        entries.Should().Equal(new SttsEntry(1, 1000), new SttsEntry(2, 2000));
    }

    /// <summary>stts 空表无采样时间声明，须显式拒绝而不是返回空数组。</summary>
    [Fact]
    public void ParseStts_EmptyTable_Throws()
    {
        byte[] payload = new FullBoxPayload().U32(0).ToArray();

        Action act = () => TimeTableParsers.ParseStts(payload);

        act.Should().Throw<NotSupportedException>().WithMessage("*stts 为空表*");
    }

    /// <summary>stts 零时长 run 会让 DTS 停滞，须显式拒绝。</summary>
    [Fact]
    public void ParseStts_ZeroDelta_Throws()
    {
        byte[] payload = new FullBoxPayload()
            .U32(1)
            .U32(1).U32(0)
            .ToArray();

        Action act = () => TimeTableParsers.ParseStts(payload);

        act.Should().Throw<NotSupportedException>().WithMessage("*stts 第 0 条 run 非法*");
    }

    /// <summary>stts 零采样数 run 是无效声明，须显式拒绝。</summary>
    [Fact]
    public void ParseStts_ZeroSampleCount_Throws()
    {
        byte[] payload = new FullBoxPayload()
            .U32(1)
            .U32(0).U32(1000)
            .ToArray();

        Action act = () => TimeTableParsers.ParseStts(payload);

        act.Should().Throw<NotSupportedException>().WithMessage("*stts 第 0 条 run 非法*");
    }

    /// <summary>stts 载荷截断时须拒绝，不得读到越界数据。</summary>
    [Fact]
    public void ParseStts_TruncatedPayload_Throws()
    {
        byte[] payload = new FullBoxPayload()
            .U32(2)
            .U32(1).U32(1000)
            .ToArray();  // 声明 2 条 run 只给了 1 条

        Action act = () => TimeTableParsers.ParseStts(payload);

        act.Should().Throw<NotSupportedException>().WithMessage("*越界*");
    }

    /// <summary>ctts v1 负偏移应读为负值（B 帧 PTS 可早于 DTS）。</summary>
    [Fact]
    public void ParseCtts_Version1NegativeOffset_ReadsSigned()
    {
        byte[] payload = new FullBoxPayload(version: 1)
            .U32(1)
            .U32(2)
            .I32(-500)
            .ToArray();

        CttsEntry[] entries = TimeTableParsers.ParseCtts(payload);

        entries.Should().ContainSingle();
        entries[0].Should().Be(new CttsEntry(2, -500));
    }

    /// <summary>ctts v0 偏移按无符号解释，大值不被当作负数。</summary>
    [Fact]
    public void ParseCtts_Version0Offset_ReadsUnsigned()
    {
        byte[] payload = new FullBoxPayload(version: 0)
            .U32(1)
            .U32(1)
            .U32(0x8000_0000)
            .ToArray();

        CttsEntry[] entries = TimeTableParsers.ParseCtts(payload);

        entries[0].SampleOffset.Should().Be(unchecked((int)0x8000_0000));
    }

    /// <summary>ctts 空 run（采样数为 0）须显式拒绝。</summary>
    [Fact]
    public void ParseCtts_ZeroSampleCount_Throws()
    {
        byte[] payload = new FullBoxPayload(version: 1)
            .U32(1)
            .U32(0)
            .I32(0)
            .ToArray();

        Action act = () => TimeTableParsers.ParseCtts(payload);

        act.Should().Throw<NotSupportedException>().WithMessage("*ctts 第 0 条 run 采样数为 0*");
    }

    /// <summary>stsc 应读出 FirstChunk 与 SamplesPerChunk 并忽略 description index。</summary>
    [Fact]
    public void ParseStsc_ValidRuns_ReturnsEntries()
    {
        byte[] payload = new FullBoxPayload()
            .U32(2)
            .U32(1).U32(4).U32(1)   // first=1, per_chunk=4, desc=1
            .U32(3).U32(2).U32(1)   // first=3, per_chunk=2, desc=1
            .ToArray();

        StscEntry[] entries = TimeTableParsers.ParseStsc(payload);

        entries.Should().Equal(new StscEntry(1, 4), new StscEntry(3, 2));
    }

    /// <summary>stsc FirstChunk 非严格递增会破坏 chunk 区间划分，须拒绝。</summary>
    [Fact]
    public void ParseStsc_NonIncreasingFirstChunk_Throws()
    {
        byte[] payload = new FullBoxPayload()
            .U32(2)
            .U32(2).U32(1).U32(1)
            .U32(2).U32(1).U32(1)
            .ToArray();

        Action act = () => TimeTableParsers.ParseStsc(payload);

        act.Should().Throw<NotSupportedException>().WithMessage("*stsc 第 1 条 run 非法*");
    }

    /// <summary>stsc FirstChunk 为 0 越出 1 起编号约定，须拒绝。</summary>
    [Fact]
    public void ParseStsc_ZeroFirstChunk_Throws()
    {
        byte[] payload = new FullBoxPayload()
            .U32(1)
            .U32(0).U32(1).U32(1)
            .ToArray();

        Action act = () => TimeTableParsers.ParseStsc(payload);

        act.Should().Throw<NotSupportedException>().WithMessage("*stsc 第 0 条 run 非法*");
    }

    /// <summary>当前只支持单描述轨道，不得静默按第一条描述解码索引为 2 的采样。</summary>
    [Fact]
    public void ParseStsc_UnsupportedDescriptionIndex_Throws()
    {
        byte[] payload = new FullBoxPayload()
            .U32(1)
            .U32(1).U32(4).U32(2)
            .ToArray();

        Action act = () => TimeTableParsers.ParseStsc(payload);

        act.Should().Throw<NotSupportedException>().WithMessage("*sample description 2*");
    }

    /// <summary>stsc 每 chunk 采样数为 0 无法展开采样，须拒绝。</summary>
    [Fact]
    public void ParseStsc_ZeroSamplesPerChunk_Throws()
    {
        byte[] payload = new FullBoxPayload()
            .U32(1)
            .U32(1).U32(0).U32(1)
            .ToArray();

        Action act = () => TimeTableParsers.ParseStsc(payload);

        act.Should().Throw<NotSupportedException>().WithMessage("*stsc 第 0 条 run 非法*");
    }

    /// <summary>stsc 空表无 chunk 映射声明，须拒绝。</summary>
    [Fact]
    public void ParseStsc_EmptyTable_Throws()
    {
        byte[] payload = new FullBoxPayload().U32(0).ToArray();

        Action act = () => TimeTableParsers.ParseStsc(payload);

        act.Should().Throw<NotSupportedException>().WithMessage("*stsc 为空表*");
    }
}
