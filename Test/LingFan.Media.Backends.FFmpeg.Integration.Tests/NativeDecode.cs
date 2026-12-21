using LingFan.Media.Abstractions;

namespace LingFan.Media.Backends.FFmpeg.Integration.Tests;

/// <summary>以公开契约驱动 FFmpeg 解封装器与解码器的测试辅助方法。</summary>
internal static class NativeDecode
{
    /// <summary>按播放器装配同款参数创建视频解码器（软解）。</summary>
    /// <param name="fixture">共享测试夹具。</param>
    /// <param name="track">视频轨道。</param>
    /// <returns>已初始化的视频解码器。</returns>
    public static IVideoDecoder CreateVideoDecoder(NativeMediaFixture fixture, MediaTrack track)
    {
        VideoTrackInfo info = track.VideoInfo ?? throw new InvalidOperationException("视频轨道缺少 VideoInfo。");
        return fixture.VideoDecoderFactory.Create(track.VideoCodec!.Value, new VideoSettings
        {
            CodecConfiguration = info.CodecConfiguration,
            TimeBase = info.TimeBase,
            Width = info.Width > 0 ? info.Width : null,
            Height = info.Height > 0 ? info.Height : null,
            EnableHardwareAcceleration = false,
        });
    }

    /// <summary>按播放器装配同款参数创建音频解码器（不重采样，保留源采样格式）。</summary>
    /// <param name="fixture">共享测试夹具。</param>
    /// <param name="track">音频轨道。</param>
    /// <returns>已初始化的音频解码器。</returns>
    public static IAudioDecoder CreateAudioDecoder(NativeMediaFixture fixture, MediaTrack track)
    {
        AudioTrackInfo info = track.AudioInfo ?? throw new InvalidOperationException("音频轨道缺少 AudioInfo。");
        return fixture.AudioDecoderFactory.Create(track.AudioCodec!.Value, new AudioSettings
        {
            CodecConfiguration = info.CodecConfiguration,
            TimeBase = info.TimeBase,
            SourceSampleRate = info.SampleRate > 0 ? info.SampleRate : null,
            SourceChannels = info.Channels > 0 ? info.Channels : null,
        });
    }

    /// <summary>解码整条视频轨（含流末冲刷），逐帧回调；回调返回后帧即释放。</summary>
    /// <param name="fixture">共享测试夹具。</param>
    /// <param name="fileName">入库样本文件名。</param>
    /// <param name="onFrame">帧回调（只读借用）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>解码完成的任务。</returns>
    public static async Task DecodeVideoAsync(
        NativeMediaFixture fixture, string fileName, Action<VideoFrame> onFrame, CancellationToken ct = default)
    {
        await using DemuxSession session = await DemuxSession.OpenAsync(fixture, fileName, ct);
        MediaTrack track = session.Demuxer.Tracks.Single(t => t.Type == TrackType.Video);
        using IVideoDecoder decoder = CreateVideoDecoder(fixture, track);
        int trackIndex = track.Index;

        while (await session.Demuxer.ReadPacketAsync(ct) is { } packet)
        {
            try
            {
                if (packet.TrackIndex != trackIndex)
                    continue;
                if (await decoder.DecodeAsync(packet) is { } frame)
                {
                    try
                    {
                        onFrame(frame);
                    }
                    finally
                    {
                        frame.Dispose();
                    }
                }
            }
            finally
            {
                packet.Dispose();
            }
        }

        while (await decoder.FlushAsync() is { } frame)
        {
            try
            {
                onFrame(frame);
            }
            finally
            {
                frame.Dispose();
            }
        }
    }

    /// <summary>解码整条音频轨（含流末冲刷），逐帧回调；回调返回后帧即释放。</summary>
    /// <param name="fixture">共享测试夹具。</param>
    /// <param name="fileName">入库样本文件名。</param>
    /// <param name="onFrame">帧回调（只读借用）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>解码完成的任务。</returns>
    public static async Task DecodeAudioAsync(
        NativeMediaFixture fixture, string fileName, Action<AudioFrame> onFrame, CancellationToken ct = default)
    {
        await using DemuxSession session = await DemuxSession.OpenAsync(fixture, fileName, ct);
        MediaTrack track = session.Demuxer.Tracks.Single(t => t.Type == TrackType.Audio);
        using IAudioDecoder decoder = CreateAudioDecoder(fixture, track);
        int trackIndex = track.Index;

        while (await session.Demuxer.ReadPacketAsync(ct) is { } packet)
        {
            try
            {
                if (packet.TrackIndex != trackIndex)
                    continue;
                if (await decoder.DecodeAsync(packet) is { } frame)
                {
                    try
                    {
                        onFrame(frame);
                    }
                    finally
                    {
                        frame.Dispose();
                    }
                }
            }
            finally
            {
                packet.Dispose();
            }
        }

        while (await decoder.FlushAsync() is { } frame)
        {
            try
            {
                onFrame(frame);
            }
            finally
            {
                frame.Dispose();
            }
        }
    }
}
