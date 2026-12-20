using AwesomeAssertions;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LingFan.Media.Core.Tests.Playback;

/// <summary>
/// MediaPlayer.StateChanged 引发点的订阅者隔离测试。
/// </summary>
/// <remarks>
/// OpenAsync 在创建流之前即触发 Opening 转换，用抛错的流工厂可在不装配真实后端的情况下
/// 确定性驱动该引发点：坏订阅者不得改变 OpenAsync 的失败语义，也不得阻断后续订阅者。
/// </remarks>
public sealed class StateChangedIsolationTests
{
    /// <summary>创建即失败的流工厂：OpenAsync 在 Opening 转换之后立即失败。</summary>
    private sealed class ThrowingStreamFactory : IMediaStreamFactory
    {
        public const string FailureMessage = "桩流工厂失败";

        public IMediaStream Create(IMediaSource source)
            => throw new InvalidOperationException(FailureMessage);

        public Task<IMediaStream> CreateAsync(IMediaSource source, CancellationToken ct = default)
            => Task.FromException<IMediaStream>(new InvalidOperationException(FailureMessage));
    }

    /// <summary>不可达的解封装工厂：流创建已失败，本工厂不应被调用。</summary>
    private sealed class UnreachableDemuxerFactory : IMediaDemuxerFactory
    {
        public IMediaDemuxer Create(IMediaStream stream)
            => throw new NotSupportedException("流创建失败后不应创建解封装器");

        public Task<IMediaDemuxer> CreateAsync(IMediaStream stream, CancellationToken ct = default)
            => throw new NotSupportedException("流创建失败后不应创建解封装器");
    }

    /// <summary>只带类型与标识符的媒体源，不触达 I/O。</summary>
    private sealed class StubSource : IMediaSource
    {
        public MediaSourceType Type => MediaSourceType.File;
        public string Identifier => "stub.mp4";
    }

    [Fact]
    public async Task OpenAsync_ThrowingStateChangedSubscriber_KeepsFailureSemanticsAndDeliversToOthers()
    {
        await using var player = new MediaPlayer(
            new ThrowingStreamFactory(), new UnreachableDemuxerFactory(),
            videoDecoderFactory: null, audioDecoderFactory: null, subtitleDecoderFactory: null,
            videoRendererFactory: null, audioOutputFactory: null,
            NullLoggerFactory.Instance, NullLogger<MediaPlayer>.Instance);

        var transitions = new List<MediaState>();
        player.StateChanged += (_, _) => throw new InvalidOperationException("订阅者故障");
        player.StateChanged += (_, e) => transitions.Add(e.NewState);

        var act = () => player.OpenAsync(new StubSource(), TestContext.Current.CancellationToken);

        // 失败语义不变：抛出的是流工厂的异常而不是订阅者的异常。
        (await act.Should().ThrowAsync<InvalidOperationException>())
            .Which.Message.Should().Be(ThrowingStreamFactory.FailureMessage);
        // Opening 转换仍送达后续订阅者；失败路径经 OnError 置 Error（同态不再发事件）。
        transitions.Should().Equal(MediaState.Opening);
        player.State.Should().Be(MediaState.Error);
    }
}
