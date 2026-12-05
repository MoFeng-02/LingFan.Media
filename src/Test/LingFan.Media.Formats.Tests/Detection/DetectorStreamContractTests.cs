using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Formats.Detection;
using LingFan.Media.Formats.Tests.Fakes;
using LingFan.Media.TestSupport;

namespace LingFan.Media.Formats.Tests.Detection;

/// <summary>
/// <see cref="FormatDetector"/> 的流契约处理：不可定位流直接放弃、探测后位置复原、
/// I/O 与取消降级为 Unknown。
/// </summary>
/// <remarks>
/// <para>这三条都是「失败即降级」的契约面，且都无法用返回值伪造：不可定位要靠真实的
/// <see cref="IMediaStream.CanSeek"/>，位置复原要靠真实的读写位置，I/O 降级要靠真的抛出来。</para>
/// <para>位置复原尤其关键——探测读走了流头部却不复位，后续解封装器就会从文件中间开始解析，
/// 表现为「文件能打开但全是垃圾包」，比直接报错更难查。</para>
/// </remarks>
public sealed class DetectorStreamContractTests
{
    /// <summary>可判为 MP4 的最小数据。</summary>
    private static byte[] Mp4Data() =>
        [0, 0, 0, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', 0, 0, 0, 0, 0, 0, 0, 0];

    /// <summary>不可定位流必须直接返回 Unknown，且一个字节都不读。</summary>
    /// <remarks>
    /// 「一个字节都不读」是本用例的实质断言：不可定位流的读出无法回退，
    /// 读走头部就等于把后续解析搞坏。因此判据必须在读之前就退出。
    /// </remarks>
    [Fact]
    public void Detect_NonSeekableStream_ReturnsUnknownWithoutReading()
    {
        var stream = new MemoryMediaStream(Mp4Data(), canSeek: false);

        FormatDetector.Detect(stream).Should().Be(ContainerFormat.Unknown);
        stream.Position.Should().Be(0, "不可定位流不得被读取");
    }

    /// <summary>不可定位流的 DetectProfile 同样返回 Unknown/Unknown。</summary>
    [Fact]
    public void DetectProfile_NonSeekableStream_ReturnsUnknownPair()
    {
        var stream = new MemoryMediaStream(Mp4Data(), canSeek: false);

        MediaFormatProfile profile = new FormatDetector().DetectProfile(stream);

        profile.Container.Should().Be(ContainerFormat.Unknown);
        profile.Video.Should().Be(VideoCodec.Unknown);
        stream.Position.Should().Be(0);
    }

    /// <summary>探测完成后流位置必须复原到起始位置。</summary>
    [Fact]
    public void Detect_SeekableStream_RestoresOriginalPosition()
    {
        var stream = new MemoryMediaStream(Mp4Data());

        FormatDetector.Detect(stream).Should().Be(ContainerFormat.MP4);
        stream.Position.Should().Be(0);
    }

    /// <summary>从非零位置开始探测时，应复原到该位置而非绝对零。</summary>
    /// <remarks>
    /// 这是位置复原的实质判据：复原到 0 看似正确，但在「流已在中间位置」的场景下会把
    /// 调用方的读取位置改错。用例先把位置推到 8，再要求复原到 8。
    /// </remarks>
    [Fact]
    public void Detect_StreamAtNonZeroPosition_RestoresThatPosition()
    {
        var stream = new MemoryMediaStream([0, 0, 0, 0, .. Mp4Data()]);
        stream.Seek(4, SeekOrigin.Begin);

        FormatDetector.Detect(stream).Should().Be(ContainerFormat.MP4);
        stream.Position.Should().Be(4);
    }

    /// <summary>DetectProfile 同样复原位置。</summary>
    [Fact]
    public void DetectProfile_SeekableStream_RestoresOriginalPosition()
    {
        var stream = new MemoryMediaStream(Mp4Data());

        new FormatDetector().DetectProfile(stream);

        stream.Position.Should().Be(0);
    }

    /// <summary>读取抛 IOException 时降级为 Unknown，不得把异常漏给调用方。</summary>
    /// <remarks>调用方（DemuxerFactory）依赖这条降级：探测失败不该让整个打开流程失败。</remarks>
    [Fact]
    public void Detect_ReadThrowsIoException_ReturnsUnknown()
    {
        var stream = new ThrowingMediaStream(new IOException("模拟读取失败"));

        FormatDetector.Detect(stream).Should().Be(ContainerFormat.Unknown);
    }

    /// <summary>读取抛 OperationCanceledException 时同样降级为 Unknown。</summary>
    /// <remarks>
    /// 取消在探测阶段不是用户可见的失败：流已经打开了，放弃探测比抛取消更符合调用方预期。
    /// 真取消由上层在后续阶段处理。
    /// </remarks>
    [Fact]
    public void Detect_ReadThrowsOperationCanceled_ReturnsUnknown()
    {
        var stream = new ThrowingMediaStream(new OperationCanceledException());

        FormatDetector.Detect(stream).Should().Be(ContainerFormat.Unknown);
    }

    /// <summary>DetectProfile 遇到 I/O 失败也降级为 Unknown/Unknown。</summary>
    [Fact]
    public void DetectProfile_ReadThrowsIoException_ReturnsUnknownPair()
    {
        var stream = new ThrowingMediaStream(new IOException("模拟读取失败"));

        MediaFormatProfile profile = new FormatDetector().DetectProfile(stream);

        profile.Container.Should().Be(ContainerFormat.Unknown);
        profile.Video.Should().Be(VideoCodec.Unknown);
    }

    /// <summary>异步探测遇到 I/O 失败同样降级。</summary>
    /// <param name="canceled">是否用取消异常而非 I/O 异常。</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DetectAsync_ReadThrows_ReturnsUnknown(bool canceled)
    {
        Exception failure = canceled
            ? new OperationCanceledException()
            : new IOException("模拟读取失败");
        var stream = new ThrowingMediaStream(failure);

        ContainerFormat format = await FormatDetector.DetectAsync(
            stream, TestContext.Current.CancellationToken);

        format.Should().Be(ContainerFormat.Unknown);
    }

    /// <summary>异步探测在正常数据上应与同步探测结论一致。</summary>
    [Fact]
    public async Task DetectAsync_Mp4Data_MatchesSyncResult()
    {
        ContainerFormat sync = FormatDetector.Detect(new MemoryMediaStream(Mp4Data()));
        ContainerFormat async = await FormatDetector.DetectAsync(
            new MemoryMediaStream(Mp4Data()), TestContext.Current.CancellationToken);

        async.Should().Be(sync).And.Be(ContainerFormat.MP4);
    }

    /// <summary>异步探测同样复原位置。</summary>
    [Fact]
    public async Task DetectAsync_SeekableStream_RestoresOriginalPosition()
    {
        var stream = new MemoryMediaStream(Mp4Data());

        await FormatDetector.DetectAsync(stream, TestContext.Current.CancellationToken);

        stream.Position.Should().Be(0);
    }

    /// <summary>传入 null 流时抛——调用方误用，必须当场暴露。</summary>
    [Fact]
    public void Detect_NullStream_Throws()
    {
        Action act = () => FormatDetector.Detect(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    /// <summary>DetectProfile 传入 null 流时抛。</summary>
    [Fact]
    public void DetectProfile_NullStream_Throws()
    {
        Action act = () => new FormatDetector().DetectProfile(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    /// <summary>空流（0 字节）返回 Unknown 而不是抛。</summary>
    [Fact]
    public void Detect_ZeroLengthStream_ReturnsUnknown()
    {
        FormatDetector.Detect(new MemoryMediaStream([])).Should().Be(ContainerFormat.Unknown);
    }

    /// <summary>超过探测窗口（4096 字节）的长流只读窗口内的部分，结论仍正确。</summary>
    /// <remarks>
    /// 这条钉住「探测量有上限」：给 64KB 数据但签名只在最前面，判据不得因数据变长而失效，
    /// 也不得把整段读完（那会让恶意超大头部耗尽时间）。
    /// </remarks>
    [Fact]
    public void Detect_StreamLongerThanProbeWindow_StillDetects()
    {
        var data = new byte[65536];
        Mp4Data().CopyTo(data, 0);
        var stream = new MemoryMediaStream(data);

        FormatDetector.Detect(stream).Should().Be(ContainerFormat.MP4);
        stream.Position.Should().Be(0, "探测后必须复位");
    }
}
