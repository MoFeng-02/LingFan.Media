using LingFan.Media.Abstractions;
using LingFan.Media.Sources;
using Microsoft.Extensions.DependencyInjection;

namespace LingFan.Media.Backends.FFmpeg.Integration.Tests;

/// <summary>一次本地文件解封装会话：持有流与解封装器，释放时一并关闭。</summary>
internal sealed class DemuxSession : IAsyncDisposable
{
    private readonly IMediaStream _stream;

    /// <summary>解封装器。</summary>
    public IMediaDemuxer Demuxer { get; }

    private DemuxSession(IMediaStream stream, IMediaDemuxer demuxer)
    {
        _stream = stream;
        Demuxer = demuxer;
    }

    /// <summary>打开入库样本并返回会话。</summary>
    /// <param name="fixture">共享测试夹具。</param>
    /// <param name="fileName">入库样本文件名。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>已打开的会话。</returns>
    public static async Task<DemuxSession> OpenAsync(NativeMediaFixture fixture, string fileName, CancellationToken ct = default)
    {
        var source = new FileMediaSource(NativeTestEnvironment.AssetPath(fileName));
        IMediaStream stream = fixture.Services.GetRequiredService<IMediaStreamFactory>().Create(source);
        IMediaDemuxer demuxer = fixture.DemuxerFactory.Create(stream);
        try
        {
            await demuxer.OpenAsync(stream, ct);
        }
        catch
        {
            demuxer.Dispose();
            stream.Close();
            throw;
        }
        return new DemuxSession(stream, demuxer);
    }

    /// <summary>读取全部包并交给回调；回调返回后包即释放。</summary>
    /// <param name="onPacket">包回调（只读借用）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>读取完成的任务。</returns>
    public async Task ReadAllPacketsAsync(Action<MediaPacket> onPacket, CancellationToken ct = default)
    {
        while (await Demuxer.ReadPacketAsync(ct) is { } packet)
        {
            try
            {
                onPacket(packet);
            }
            finally
            {
                packet.Dispose();
            }
        }
    }

    /// <summary>释放解封装器并关闭流。</summary>
    /// <returns>已完成的任务。</returns>
    public ValueTask DisposeAsync()
    {
        Demuxer.Dispose();
        _stream.Close();
        return ValueTask.CompletedTask;
    }
}
