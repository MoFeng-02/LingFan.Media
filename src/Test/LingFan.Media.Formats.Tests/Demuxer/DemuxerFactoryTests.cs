using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Formats;
using LingFan.Media.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace LingFan.Media.Formats.Tests;

/// <summary>
/// <see cref="DemuxerFactory"/> 的路由契约：探测结论只用于日志、实际创建一律委托后备工厂、
/// 未注册后备工厂时显式抛错、探测失败不阻断创建。
/// </summary>
/// <remarks>
/// <para>本类测的是「工厂的职责边界」而不是解封装本身：工厂不负责解析容器，
/// 只负责把流交给正确的后端。因此断言集中在「后备工厂是否被调用、传了什么、什么条件下不调用」。</para>
/// <para>没有后备工厂时必须抛 <see cref="InvalidOperationException"/> 而不是返回 null 或静默降级——
/// 一个返回 null 的工厂会让调用方在很远的地方空引用，把「配置缺失」伪装成「播放崩溃」。</para>
/// </remarks>
public sealed class DemuxerFactoryTests
{
    /// <summary>可判为 MP4 的数据。</summary>
    private static byte[] Mp4Data() =>
        [0, 0, 0, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', 0, 0, 0, 0];

    /// <summary>无后备工厂时创建应抛，错误信息需指出缺什么。</summary>
    [Fact]
    public void Create_WithoutFallbackFactory_Throws()
    {
        var factory = new DemuxerFactory(NullLogger<DemuxerFactory>.Instance);

        Action act = () => factory.Create(new MemoryMediaStream(Mp4Data()));

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*未注册任何后端 Demuxer 工厂*");
    }

    /// <summary>无后备工厂时异步创建同样抛。</summary>
    [Fact]
    public async Task CreateAsync_WithoutFallbackFactory_Throws()
    {
        var factory = new DemuxerFactory(NullLogger<DemuxerFactory>.Instance);

        Func<Task> act = () => factory.CreateAsync(
            new MemoryMediaStream(Mp4Data()), TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*未注册任何后端 Demuxer 工厂*");
    }

    /// <summary>有后备工厂时应把流原样交给它，并返回它的产物。</summary>
    [Fact]
    public void Create_WithFallbackFactory_DelegatesAndReturnsItsResult()
    {
        IMediaDemuxer expected = Substitute.For<IMediaDemuxer>();
        var stream = new MemoryMediaStream(Mp4Data());
        var factory = new DemuxerFactory(
            NullLogger<DemuxerFactory>.Instance, _ => expected);

        IMediaDemuxer actual = factory.Create(stream);

        actual.Should().BeSameAs(expected);
    }

    /// <summary>交给后备工厂的流必须是调用方传入的那一个，不得替换或包装。</summary>
    /// <remarks>
    /// 这条钉住「工厂不拥有流」：若工厂在探测后自行 Seek 或包装流，
    /// 后端拿到的就不是原始流，按地址打开的路径会失效。
    /// </remarks>
    [Fact]
    public void Create_PassesSameStreamInstanceToFallback()
    {
        IMediaStream? received = null;
        var stream = new MemoryMediaStream(Mp4Data());
        var factory = new DemuxerFactory(
            NullLogger<DemuxerFactory>.Instance, s =>
            {
                received = s;
                return Substitute.For<IMediaDemuxer>();
            });

        factory.Create(stream);

        received.Should().BeSameAs(stream);
    }

    /// <summary>每次创建都应调用一次后备工厂（工厂本身无状态，不缓存实例）。</summary>
    [Fact]
    public void Create_CalledTwice_InvokesFallbackTwice()
    {
        int calls = 0;
        var factory = new DemuxerFactory(
            NullLogger<DemuxerFactory>.Instance, _ =>
            {
                calls++;
                return Substitute.For<IMediaDemuxer>();
            });

        factory.Create(new MemoryMediaStream(Mp4Data()));
        factory.Create(new MemoryMediaStream(Mp4Data()));

        calls.Should().Be(2);
    }

    /// <summary>流不可定位（探测放弃）时仍应交给后备工厂——探测失败不等于不能打开。</summary>
    /// <remarks>
    /// 这是「探测只用于日志」这条设计的直接体现：不可定位流探测不出格式，
    /// 但后端可能靠 URL 自己打开，因此工厂不得因此拒绝创建。
    /// </remarks>
    [Fact]
    public void Create_NonSeekableStream_StillDelegates()
    {
        IMediaDemuxer expected = Substitute.For<IMediaDemuxer>();
        var factory = new DemuxerFactory(
            NullLogger<DemuxerFactory>.Instance, _ => expected);

        IMediaDemuxer actual = factory.Create(new MemoryMediaStream(Mp4Data(), canSeek: false));

        actual.Should().BeSameAs(expected);
    }

    /// <summary>无法识别格式时仍应交给后备工厂。</summary>
    [Fact]
    public void Create_UnknownFormat_StillDelegates()
    {
        IMediaDemuxer expected = Substitute.For<IMediaDemuxer>();
        var factory = new DemuxerFactory(
            NullLogger<DemuxerFactory>.Instance, _ => expected);

        IMediaDemuxer actual = factory.Create(new MemoryMediaStream([1, 2, 3, 4, 5]));

        actual.Should().BeSameAs(expected);
    }

    /// <summary>异步创建应委托并返回后备工厂产物。</summary>
    [Fact]
    public async Task CreateAsync_WithFallbackFactory_DelegatesAndReturnsItsResult()
    {
        IMediaDemuxer expected = Substitute.For<IMediaDemuxer>();
        var factory = new DemuxerFactory(
            NullLogger<DemuxerFactory>.Instance, _ => expected);

        IMediaDemuxer actual = await factory.CreateAsync(
            new MemoryMediaStream(Mp4Data()), TestContext.Current.CancellationToken);

        actual.Should().BeSameAs(expected);
    }

    /// <summary>传入 null 流时抛，且不得调用后备工厂。</summary>
    [Fact]
    public void Create_NullStream_ThrowsWithoutDelegating()
    {
        int calls = 0;
        var factory = new DemuxerFactory(
            NullLogger<DemuxerFactory>.Instance, _ =>
            {
                calls++;
                return Substitute.For<IMediaDemuxer>();
            });

        Action act = () => factory.Create(null!);

        act.Should().Throw<ArgumentNullException>();
        calls.Should().Be(0, "参数校验必须先于任何委托");
    }

    /// <summary>异步创建传入 null 流时抛。</summary>
    [Fact]
    public async Task CreateAsync_NullStream_Throws()
    {
        var factory = new DemuxerFactory(NullLogger<DemuxerFactory>.Instance);

        Func<Task> act = () => factory.CreateAsync(null!);

        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    /// <summary>后备工厂自身抛异常时应原样向上传播，不得被吞成 null。</summary>
    /// <remarks>
    /// 探测阶段的异常降级为 Unknown 是有意的；但后备工厂的失败是「真的建不出来」，
    /// 必须让调用方看见——否则会表现为「播放器打开了但没轨道」。
    /// </remarks>
    [Fact]
    public void Create_FallbackFactoryThrows_PropagatesException()
    {
        var factory = new DemuxerFactory(
            NullLogger<DemuxerFactory>.Instance,
            _ => throw new InvalidOperationException("后端不可用"));

        Action act = () => factory.Create(new MemoryMediaStream(Mp4Data()));

        act.Should().Throw<InvalidOperationException>().WithMessage("*后端不可用*");
    }

    /// <summary>构造时传 null 日志器应抛。</summary>
    [Fact]
    public void Constructor_NullLogger_Throws()
    {
        Action act = () => new DemuxerFactory(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    /// <summary>探测后流位置必须复位，后端才能从头解析。</summary>
    /// <remarks>
    /// 这条是工厂与探测器的接缝：工厂内部调了 Detect，若探测器不复位，
    /// 后端拿到的流就已在中间位置。用例把断言放在工厂层面，保证接缝整体正确，
    /// 而不只是单个组件正确。
    /// </remarks>
    [Fact]
    public void Create_AfterDetection_StreamPositionRestored()
    {
        var stream = new MemoryMediaStream(Mp4Data());
        var factory = new DemuxerFactory(
            NullLogger<DemuxerFactory>.Instance, _ => Substitute.For<IMediaDemuxer>());

        factory.Create(stream);

        stream.Position.Should().Be(0);
    }
}
