using System.Buffers;
using AwesomeAssertions;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Outputs.Wasapi.Tests;

/// <summary>
/// WASAPI 提交快照契约：Submit 在调用方线程同步拷贝 PCM，渲染线程只读副本；
/// 调用方返回后原帧可立即归池复用（重写缓冲/释放原生所有者），快照不受影响。
/// </summary>
/// <remarks>
/// 失效面：取消等待后 Core 立即归池原帧，渲染线程若仍读原帧，会读到被解码器复写的 PCM
/// 或已释放的原生缓冲（串音/损坏/悬垂访问）。快照不独立即证明缺陷。
/// </remarks>
public sealed class SubmitSnapshotTests
{
    /// <summary>原帧缓冲被复用重写、元数据被 Reset 改写后，快照仍保持提交时刻的 PCM 与元数据。</summary>
    [Fact]
    public void CreateFrameItem_OriginalBufferReused_SnapshotKeepsPcmAndMetadata()
    {
        var pcm = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        var frame = new AudioFrame(pcm, 48000, 2, SampleFormat.S16,
            TimeSpan.FromMilliseconds(40), TimeSpan.FromMilliseconds(20), 2);

        var item = WasapiRenderLoop.CreateFrameItem(frame, CancellationToken.None);
        try
        {
            // 模拟归池复用：同一缓冲被下一帧复写，帧壳元数据被 Reset 改写。
            Array.Fill(pcm, (byte)9);
            frame.Reset(new byte[] { 9, 9 }, 44100, 1, SampleFormat.F32,
                TimeSpan.FromMilliseconds(80), TimeSpan.FromMilliseconds(10), 1);

            var snapshot = item.Frame!;
            snapshot.Data.Span.ToArray().Should().Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
            snapshot.SampleRate.Should().Be(48000);
            snapshot.Channels.Should().Be(2);
            snapshot.SampleFormat.Should().Be(SampleFormat.S16);
            snapshot.Timestamp.Should().Be(TimeSpan.FromMilliseconds(40));
            snapshot.Duration.Should().Be(TimeSpan.FromMilliseconds(20));
            snapshot.FrameCount.Should().Be(2);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(item.PcmBuffer!);
        }
    }

    /// <summary>零拷贝原帧 Dispose（所有者释放并作废缓冲）后，快照数据仍完整且所有者恰释放一次。</summary>
    [Fact]
    public void CreateFrameItem_ZeroCopyOwnerReleased_SnapshotSurvivesAndOwnerDisposedOnce()
    {
        var pcm = new byte[] { 10, 20, 30, 40 };
        var owner = ClearingOwner.For(pcm);
        var frame = new AudioFrame();
        frame.Reset(pcm, 48000, 1, SampleFormat.S16,
            TimeSpan.Zero, TimeSpan.FromMilliseconds(10), 2, owner);

        var item = WasapiRenderLoop.CreateFrameItem(frame, CancellationToken.None);
        try
        {
            frame.Dispose();

            owner.DisposeCount.Should().Be(1, "快照不得持有或重复释放原帧所有者");
            item.Frame!.Data.Span.ToArray().Should().Equal(new byte[] { 10, 20, 30, 40 });
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(item.PcmBuffer!);
        }
    }

    /// <summary>模拟零拷贝所有者：释放时作废底层缓冲（原生缓冲归还后被复用的托管等价物）。</summary>
    private sealed class ClearingOwner : IDisposable
    {
        private readonly byte[] _buffer;

        private ClearingOwner(byte[] buffer) => _buffer = buffer;

        public int DisposeCount { get; private set; }

        public static ClearingOwner For(byte[] buffer) => new(buffer);

        public void Dispose()
        {
            DisposeCount++;
            Array.Clear(_buffer);
        }
    }
}
