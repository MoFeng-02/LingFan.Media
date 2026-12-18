using LingFan.Media.Backends.OpenHarmony.Interop;

namespace LingFan.Media.Backends.OpenHarmony.Demuxer;

/// <summary>
/// 轨道与元数据解析分部：遍历 OH_AVSource 各轨道格式，映射为契约层轨道模型。
/// </summary>
internal sealed partial class OpenHarmonyDemuxer
{
    private (IReadOnlyList<MediaTrack> Tracks, MediaMetadata Metadata) ParseTracksAndMetadata(nint source)
    {
        var list = new List<MediaTrack>();
        long maxDurationUs = 0;
        string? title = null;
        string? containerMime = null;

        nint sourceFormat = OhosAvSource.OH_AVSource_GetSourceFormat(source);
        int trackCount = 0;
        if (sourceFormat != nint.Zero)
        {
            try
            {
                OhosMediaCore.OH_AVFormat_GetIntValue(sourceFormat, OhosMediaKeys.TrackCount, out trackCount);
                if (OhosMediaCore.OH_AVFormat_GetLongValue(sourceFormat, OhosMediaKeys.Duration, out long durUs)
                    && durUs > maxDurationUs)
                    maxDurationUs = durUs;
                title = ReadString(sourceFormat, OhosMediaKeys.Title);
                containerMime = ReadString(sourceFormat, OhosMediaKeys.CodecMime);
            }
            finally
            {
                OhosMediaCore.OH_AVFormat_Destroy(sourceFormat);
            }
        }
        if (trackCount <= 0)
            throw new NotSupportedException("OH_AVSource 未解析出任何轨道（容器不受支持或文件损坏）。");

        for (uint i = 0; i < (uint)trackCount; i++)
        {
            nint fmt = OhosAvSource.OH_AVSource_GetTrackFormat(source, i);
            if (fmt == nint.Zero) continue;
            try
            {
                var track = BuildTrack((int)i, fmt);
                if (track is null) continue;
                list.Add(track);
                if (OhosMediaCore.OH_AVFormat_GetLongValue(fmt, OhosMediaKeys.Duration, out long d)
                    && d > maxDurationUs)
                    maxDurationUs = d;
            }
            finally
            {
                OhosMediaCore.OH_AVFormat_Destroy(fmt);
            }
        }

        if (list.Count == 0)
            throw new NotSupportedException("OH_AVSource 轨道中无可消费的音视频轨道。");

        var metadata = new MediaMetadata
        {
            Title = title,
            Duration = maxDurationUs > 0 ? TimeSpan.FromTicks(maxDurationUs * 10) : TimeSpan.Zero,
            ContainerFormat = OpenHarmonyCodecMaps.MimeToContainerFormat(containerMime),
        };
        return (list, metadata);
    }

    private MediaTrack? BuildTrack(int index, nint fmt)
    {
        string? mime = ReadString(fmt, OhosMediaKeys.CodecMime);
        var type = OpenHarmonyCodecMaps.MimeToTrackType(mime);
        if (type is null) return null;

        OhosMediaCore.OH_AVFormat_GetLongValue(fmt, OhosMediaKeys.Duration, out long durUs);
        OhosMediaCore.OH_AVFormat_GetLongValue(fmt, OhosMediaKeys.Bitrate, out long bitrate);
        var duration = durUs > 0 ? TimeSpan.FromTicks(durUs * 10) : TimeSpan.Zero;
        string? language = ReadString(fmt, OhosMediaKeys.Language);
        byte[] codecConfig = ReadBuffer(fmt, OhosMediaKeys.CodecConfig);

        VideoTrackInfo? vinfo = null;
        AudioTrackInfo? ainfo = null;
        VideoCodec? vcodec = null;
        AudioCodec? acodec = null;

        switch (type.Value)
        {
            case TrackType.Video:
            {
                vcodec = OpenHarmonyCodecMaps.MimeToVideoCodec(mime);
                OhosMediaCore.OH_AVFormat_GetIntValue(fmt, OhosMediaKeys.Width, out int w);
                OhosMediaCore.OH_AVFormat_GetIntValue(fmt, OhosMediaKeys.Height, out int h);
                OhosMediaCore.OH_AVFormat_GetDoubleValue(fmt, OhosMediaKeys.FrameRate, out double fps);
                OhosMediaCore.OH_AVFormat_GetIntValue(fmt, OhosMediaKeys.Rotation, out int rotation);
                vinfo = new VideoTrackInfo
                {
                    Width = w,
                    Height = h,
                    FrameRate = (float)fps,
                    // 解码器实际输出格式在 Initialize 时由输出描述确定，此处占位
                    PixelFormat = PixelFormat.YUV420P,
                    Duration = duration,
                    CodecConfiguration = codecConfig,
                    // OHOS 时间戳统一微秒，流时间基即 1/1000000
                    TimeBase = new Rational(1, 1_000_000),
                };
                if (rotation is 90 or 180 or 270)
                    _logger.LogDebug("[OHOS-DEMUX] 轨道 {Index} 显示旋转 {Rotation} 度", index, rotation);
                break;
            }
            case TrackType.Audio:
            {
                acodec = OpenHarmonyCodecMaps.MimeToAudioCodec(mime);
                OhosMediaCore.OH_AVFormat_GetIntValue(fmt, OhosMediaKeys.AudioSampleRate, out int rate);
                OhosMediaCore.OH_AVFormat_GetIntValue(fmt, OhosMediaKeys.AudioChannelCount, out int channels);
                OhosMediaCore.OH_AVFormat_GetIntValue(fmt, OhosMediaKeys.BitsPerCodedSample, out int bits);
                ainfo = new AudioTrackInfo
                {
                    SampleRate = rate,
                    Channels = channels,
                    BitsPerSample = bits,
                    Duration = duration,
                    CodecConfiguration = codecConfig,
                    TimeBase = new Rational(1, 1_000_000),
                };
                break;
            }
            case TrackType.Subtitle:
                // 字幕轨道保留声明但不选中（本后端当前不消费字幕数据）。
                break;
        }

        return new MediaTrack
        {
            Index = index,
            Type = type.Value,
            VideoCodec = vcodec,
            AudioCodec = acodec,
            Language = language,
            BitRate = bitrate,
            VideoInfo = vinfo,
            AudioInfo = ainfo,
        };
    }

    private static string? ReadString(nint fmt, string key)
    {
        if (OhosMediaCore.OH_AVFormat_GetStringValue(fmt, key, out nint ptr) && ptr != nint.Zero)
            return Marshal.PtrToStringUTF8(ptr);
        return null;
    }

    private static byte[] ReadBuffer(nint fmt, string key)
    {
        if (OhosMediaCore.OH_AVFormat_GetBuffer(fmt, key, out nint addr, out nuint size)
            && addr != nint.Zero && size > 0 && size <= int.MaxValue)
        {
            var data = new byte[(int)size];
            Marshal.Copy(addr, data, 0, data.Length);
            return data;
        }
        return Array.Empty<byte>();
    }

    /// <summary>轨道读样缓冲初始容量：max-input-size 优先，缺省 256 KiB，下限 64 KiB。</summary>
    private static int InitialSampleCapacity(MediaTrack track)
    {
        const int floor = 64 * 1024;
        const int fallback = 256 * 1024;
        // 视频关键帧可能远大于均值：max-input-size 缺失时视频给 1 MiB 起步。
        int capacity = track.Type == TrackType.Video ? 1024 * 1024 : fallback;
        return Math.Max(capacity, floor);
    }
}