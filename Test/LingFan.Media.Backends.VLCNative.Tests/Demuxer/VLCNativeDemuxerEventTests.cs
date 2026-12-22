using System.Runtime.InteropServices;
using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.VLCNative.Demuxer;
using LingFan.Media.Backends.VLCNative.Interop;
using Microsoft.Extensions.Logging.Abstractions;

namespace LingFan.Media.Backends.VLCNative.Tests;

/// <summary>
/// VLC 播放器事件语义探针：不加载原生 libvlc，向事件回调投递带事件类型的 libvlc_event_t 头部，
/// 验证 EncounteredError 使 ReadPacketAsync 抛出故障、EndReached 仍返回 null，
/// 取消与释放保持原有异常语义，定位回跳清除错误状态并重建通道。
/// </summary>
public sealed class VLCNativeDemuxerEventTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>错误事件登记错误并完成通道后，读取必须抛出带事件上下文的异常而不是返回 null（EOF）。</summary>
    [Fact]
    public async Task EncounteredError_ReadPacketAsyncThrowsInsteadOfReturningNull()
    {
        using var demuxer = CreateDemuxer();

        RaiseEvent(demuxer, LibVlcTypes.EventMediaPlayerEncounteredError);

        Func<Task> act = async () => { _ = await demuxer.ReadPacketAsync(Ct); };
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*EncounteredError*");
    }

    /// <summary>正常 EndReached 仍以 null 表示流结束。</summary>
    [Fact]
    public async Task EndReached_ReadPacketAsyncReturnsNull()
    {
        using var demuxer = CreateDemuxer();

        RaiseEvent(demuxer, LibVlcTypes.EventMediaPlayerEndReached);

        MediaPacket? packet = await demuxer.ReadPacketAsync(Ct);
        packet.Should().BeNull();
    }

    /// <summary>错误登记后即使又收到 EndReached，也不得被误判为正常结束。</summary>
    [Fact]
    public async Task EncounteredError_FollowedByEndReached_StillThrows()
    {
        using var demuxer = CreateDemuxer();

        RaiseEvent(demuxer, LibVlcTypes.EventMediaPlayerEncounteredError);
        RaiseEvent(demuxer, LibVlcTypes.EventMediaPlayerEndReached);

        Func<Task> act = async () => { _ = await demuxer.ReadPacketAsync(Ct); };
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    /// <summary>等待读包时取消令牌必须抛出 OperationCanceledException，不能返回 null 冒充流结束。</summary>
    [Fact]
    public async Task ReadPacketAsync_WaitingWhenCancelled_ThrowsOperationCanceledException()
    {
        using var demuxer = CreateDemuxer();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        ValueTask<MediaPacket?> pending = demuxer.ReadPacketAsync(cts.Token);
        await Task.Delay(50, Ct);
        pending.IsCompleted.Should().BeFalse("无包且未终止时读取应处于等待状态");

        cts.Cancel();
        Func<Task> act = async () => { _ = await pending; };
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    /// <summary>已释放实例读取必须抛出 ObjectDisposedException。</summary>
    [Fact]
    public async Task ReadPacketAsync_AfterDispose_ThrowsObjectDisposedException()
    {
        var demuxer = CreateDemuxer();
        demuxer.Dispose();

        Func<Task> act = async () => { _ = await demuxer.ReadPacketAsync(Ct); };
        await act.Should().ThrowAsync<ObjectDisposedException>();
    }

    /// <summary>错误后显式回跳清除错误状态并重建通道：读取等待新包而不是立刻重抛旧错误。</summary>
    [Fact]
    public async Task PrepareChannelsForSeek_AfterError_ClearsErrorAndRebuildsChannels()
    {
        using var demuxer = CreateDemuxer();
        RaiseEvent(demuxer, LibVlcTypes.EventMediaPlayerEncounteredError);

        Func<Task> before = async () => { _ = await demuxer.ReadPacketAsync(Ct); };
        await before.Should().ThrowAsync<InvalidOperationException>();

        demuxer.PrepareChannelsForSeek().Should().BeTrue("此前已登记播放错误，回跳需重启播放并重建通道");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        ValueTask<MediaPacket?> pending = demuxer.ReadPacketAsync(cts.Token);
        await Task.Delay(50, Ct);
        pending.IsCompleted.Should().BeFalse("清除错误并重建通道后读取应等待新包，而不是立刻返回 null 或重抛旧错误");

        cts.Cancel();
        Func<Task> after = async () => { _ = await pending; };
        await after.Should().ThrowAsync<OperationCanceledException>();
    }

    private static VLCNativeDemuxer CreateDemuxer() =>
        new(NullLogger<VLCNativeDemuxer>.Instance);

    private static void RaiseEvent(VLCNativeDemuxer demuxer, int eventType)
    {
        nint args = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            Marshal.WriteInt32(args, eventType);
            demuxer.OnMediaPlayerEvent(args, IntPtr.Zero);
        }
        finally
        {
            Marshal.FreeHGlobal(args);
        }
    }
}
