using AwesomeAssertions;
using LingFan.Media.Formats.MP4.SampleTable;
using LingFan.Media.TestSupport;

namespace LingFan.Media.Formats.MP4.Tests;

/// <summary>
/// <see cref="LayoutTableParsers"/> 的字节级解析语义：恒定/变长展开、64 位偏移、同步序号递增。
/// </summary>
public sealed class LayoutTableParsersTests
{
    /// <summary>stsz 恒定大小形态应按采样数展开成等长数组。</summary>
    [Fact]
    public void ParseStsz_UniformSize_ExpandsToAllSamples()
    {
        byte[] payload = new FullBoxPayload()
            .U32(512)   // sample_size 恒定
            .U32(3)     // sample_count
            .ToArray();

        uint[] sizes = LayoutTableParsers.ParseStsz(payload);

        sizes.Should().Equal(512u, 512u, 512u);
    }

    /// <summary>stsz 变长形态应逐采样读出实际大小。</summary>
    [Fact]
    public void ParseStsz_VariableSizes_ReadsEachEntry()
    {
        byte[] payload = new FullBoxPayload()
            .U32(0)     // sample_size = 0 表示变长
            .U32(3)
            .U32(100).U32(200).U32(300)
            .ToArray();

        uint[] sizes = LayoutTableParsers.ParseStsz(payload);

        sizes.Should().Equal(100u, 200u, 300u);
    }

    /// <summary>stsz 采样数为 0 属空轨道，须显式拒绝。</summary>
    [Fact]
    public void ParseStsz_ZeroSampleCount_Throws()
    {
        byte[] payload = new FullBoxPayload().U32(0).U32(0).ToArray();

        Action act = () => LayoutTableParsers.ParseStsz(payload);

        act.Should().Throw<NotSupportedException>().WithMessage("*stsz 采样数为 0*");
    }

    /// <summary>stsz 变长表出现 0 大小采样是损坏，须拒绝。</summary>
    [Fact]
    public void ParseStsz_ZeroSizeEntry_Throws()
    {
        byte[] payload = new FullBoxPayload()
            .U32(0)
            .U32(2)
            .U32(100).U32(0)
            .ToArray();

        Action act = () => LayoutTableParsers.ParseStsz(payload);

        act.Should().Throw<NotSupportedException>().WithMessage("*stsz 第 1 个采样大小为 0*");
    }

    /// <summary>stco 32 位偏移应零扩展为 64 位值。</summary>
    [Fact]
    public void ParseStco_ReadsOffsets()
    {
        byte[] payload = new FullBoxPayload()
            .U32(2)
            .U32(48)
            .U32(4096)
            .ToArray();

        ulong[] offsets = LayoutTableParsers.ParseStco(payload);

        offsets.Should().Equal(48UL, 4096UL);
    }

    /// <summary>stco 空表无 chunk 偏移，须显式拒绝。</summary>
    [Fact]
    public void ParseStco_EmptyTable_Throws()
    {
        byte[] payload = new FullBoxPayload().U32(0).ToArray();

        Action act = () => LayoutTableParsers.ParseStco(payload);

        act.Should().Throw<NotSupportedException>().WithMessage("*stco 为空表*");
    }

    /// <summary>co64 应读出完整 64 位偏移（大于 4GB 的文件必需）。</summary>
    [Fact]
    public void ParseCo64_ReadsWideOffsets()
    {
        byte[] payload = new FullBoxPayload()
            .U32(1)
            .U64(0x1_2345_6789_ABUL)
            .ToArray();

        ulong[] offsets = LayoutTableParsers.ParseCo64(payload);

        offsets.Should().ContainSingle();
        offsets[0].Should().Be(0x1_2345_6789_ABUL);
    }

    /// <summary>co64 空表须显式拒绝。</summary>
    [Fact]
    public void ParseCo64_EmptyTable_Throws()
    {
        byte[] payload = new FullBoxPayload().U32(0).ToArray();

        Action act = () => LayoutTableParsers.ParseCo64(payload);

        act.Should().Throw<NotSupportedException>().WithMessage("*co64 为空表*");
    }

    /// <summary>stss 应读严格递增的关键帧序号。</summary>
    [Fact]
    public void ParseStss_IncreasingNumbers_ReturnsSequence()
    {
        byte[] payload = new FullBoxPayload()
            .U32(3)
            .U32(1).U32(25).U32(50)
            .ToArray();

        uint[] numbers = LayoutTableParsers.ParseStss(payload);

        numbers.Should().Equal(1u, 25u, 50u);
    }

    /// <summary>stss 序号重复或回退会让二分定位失效，须拒绝。</summary>
    [Fact]
    public void ParseStss_NonIncreasingNumbers_Throws()
    {
        byte[] payload = new FullBoxPayload()
            .U32(2)
            .U32(25).U32(25)
            .ToArray();

        Action act = () => LayoutTableParsers.ParseStss(payload);

        act.Should().Throw<NotSupportedException>().WithMessage("*stss 第 1 条序号非法*");
    }

    /// <summary>stss 序号 0 越出 1 起编号约定，须拒绝。</summary>
    [Fact]
    public void ParseStss_ZeroNumber_Throws()
    {
        byte[] payload = new FullBoxPayload()
            .U32(1)
            .U32(0)
            .ToArray();

        Action act = () => LayoutTableParsers.ParseStss(payload);

        act.Should().Throw<NotSupportedException>().WithMessage("*stss 第 0 条序号非法*");
    }

    /// <summary>stss 空表须显式拒绝（缺失 stss 由调用方按全同步处理，不走本方法）。</summary>
    [Fact]
    public void ParseStss_EmptyTable_Throws()
    {
        byte[] payload = new FullBoxPayload().U32(0).ToArray();

        Action act = () => LayoutTableParsers.ParseStss(payload);

        act.Should().Throw<NotSupportedException>().WithMessage("*stss 为空表*");
    }
}
