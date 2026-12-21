using LingFan.Media.Abstractions;
using LingFan.Media.Sources;

namespace LingFan.Media.Backends.MediaFoundation.Tests;

/// <summary>一次本地文件 MF 解封装会话：持有流与解封装器，释放时一并关闭。</summary>
internal sealed class MfDemuxSession : IAsyncDisposable
{
    private readonly IMediaStream _stream;

    /// <summary>解封装器。</summary>
    public IMediaDemuxer Demuxer { get; }

    private MfDemuxSession(IMediaStream stream, IMediaDemuxer demuxer)
    {
        _stream = stream;
        Demuxer = demuxer;
    }

    /// <summary>打开入库样本并返回会话。</summary>
    /// <param name="fixture">共享测试夹具。</param>
    /// <param name="fileName">入库样本文件名。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>已打开的会话。</returns>
    public static async Task<MfDemuxSession> OpenAsync(MfFixture fixture, string fileName, CancellationToken ct = default)
    {
        var source = new FileMediaSource(MfTestEnvironment.AssetPath(fileName));
        IMediaStream stream = fixture.StreamFactory.Create(source);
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
        return new MfDemuxSession(stream, demuxer);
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
