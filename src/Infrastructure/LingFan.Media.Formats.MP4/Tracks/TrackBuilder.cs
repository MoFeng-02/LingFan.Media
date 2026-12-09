using LingFan.Media.Formats.MP4.Container;
using LingFan.Media.Formats.MP4.SampleTable;

namespace LingFan.Media.Formats.MP4.Tracks;

/// <summary>一条已就绪的对外视频轨道：契约描述 + 采样索引 + 时间换算参数。</summary>
/// <param name="Track">契约轨道描述（Index 为对外轨道索引）。</param>
/// <param name="Samples">采样统一索引（解码序）。</param>
/// <param name="Timescale">媒体时间刻度。</param>
/// <param name="PtsOffsetTicks">呈现时间平移（elst：-media_time 换算 ticks；空编辑为前置延迟）。</param>
internal sealed record VideoTrack(
    MediaTrack Track, SampleIndex Samples, uint Timescale, long PtsOffsetTicks);

/// <summary>
/// 轨道构建器：moov 中间模型 -> 契约 <see cref="MediaTrack"/> 列表。
/// </summary>
/// <remarks>
/// <b>当前只暴露视频轨</b>（H.264/H.265）：音频/字幕/hint 轨跳过不建索引消费。
/// 含音频轨的文件仍可打开（只播视频）；无任何可支持视频轨时显式拒绝走回退。
/// 时间换算：采样表时间戳单位为媒体 timescale，对外统一 TimeSpan；
/// elst 单 entry 的 media_time 平移在此折算（复杂形态已在解析期拒绝）。
/// </remarks>
internal static class TrackBuilder
{
    /// <summary>构建对外视频轨道列表。</summary>
    /// <param name="moov">moov 走读产物。</param>
    /// <returns>可播放视频轨列表（至少 1 条）。</returns>
    /// <exception cref="NotSupportedException">无可支持的视频轨。</exception>
    public static IReadOnlyList<VideoTrack> BuildVideoTracks(MoovModel moov)
    {
        var result = new List<VideoTrack>();
        foreach (var model in moov.Tracks)
        {
            if (!model.IsVideo || model.Samples == null) continue;
            VideoCodec codec = model.SampleEntryType switch
            {
                BoxTypes.Avc1 or BoxTypes.Avc3 => VideoCodec.H264,
                BoxTypes.Hev1 or BoxTypes.Hvc1 => VideoCodec.H265,
                _ => throw new NotSupportedException(
                    $"视频采样条目类型 0x{model.SampleEntryType:X8} 首期不支持，由回退处理。"),
            };
            if (model.CodecConfiguration == null || model.CodecConfiguration.Length == 0)
                throw new NotSupportedException("视频轨缺少解码器配置（avcC/hvcC），无法初始化硬解。");

            var samples = model.Samples;
            double ticksPerUnit = (double)TimeSpan.TicksPerSecond / model.MediaTimescale;
            // elst：media_time>0 -> 呈现自平移后的媒体时间起（PTS 减 media_time）；
            // 空编辑（media_time=-1）-> 前置呈现延迟（PTS 加 segment_duration，影片 timescale）。
            long offsetTicks = model.EditMediaTime > 0
                ? -ToTicksChecked(model.EditMediaTime * ticksPerUnit, "elst media_time")
                : ToTicksChecked(model.EditEmptyDuration * ((double)TimeSpan.TicksPerSecond / moov.Header.Timescale), "elst 空编辑时长");

            var info = new VideoTrackInfo
            {
                Width = model.CodedWidth > 0 ? model.CodedWidth : model.DisplayWidth,
                Height = model.CodedHeight > 0 ? model.CodedHeight : model.DisplayHeight,
                FrameRate = EstimateFrameRate(samples, model.MediaTimescale),
                Duration = TimeSpan.FromTicks(ToTicksChecked(model.MediaDuration * ticksPerUnit, "媒体时长")),
                CodecConfiguration = model.CodecConfiguration,
                TimeBase = new Rational(1, (int)model.MediaTimescale),
            };
            var track = new MediaTrack
            {
                Index = result.Count,
                Type = TrackType.Video,
                VideoCodec = codec,
                Language = model.Language,
                IsDefault = result.Count == 0,
                VideoInfo = info,
            };
            result.Add(new VideoTrack(track, samples, model.MediaTimescale, offsetTicks));
        }
        if (result.Count == 0)
            throw new NotSupportedException("文件无可支持的视频轨（首期仅 H.264/H.265 视频轨），由回退处理。");
        return result;
    }

    /// <summary>时长换算（媒体单位 -> TimeSpan ticks），越界显式拒绝。</summary>
    /// <param name="ticks">换算后的 ticks（double 域）。</param>
    /// <param name="what">用于异常消息的字段名。</param>
    /// <exception cref="NotSupportedException">换算结果超出 TimeSpan 可表示范围。</exception>
    internal static long ToTicksChecked(double ticks, string what)
    {
        // double → long 的越界转换结果未定义，必须先在 double 域判界，否则会静默产出垃圾时长
        if (double.IsNaN(ticks) || ticks < TimeSpan.MinValue.Ticks || ticks > TimeSpan.MaxValue.Ticks)
            throw new NotSupportedException($"{what}换算结果超出 TimeSpan 可表示范围。");
        return (long)ticks;
    }

    /// <summary>由前若干采样时长中位估计帧率（VFR 流为近似值，仅供 UI 展示）。</summary>
    private static float EstimateFrameRate(SampleIndex samples, uint timescale)
    {
        int n = Math.Min(samples.Count, 32);
        long total = 0;
        for (int i = 0; i < n; i++) total += samples[i].Duration;
        return total <= 0 ? 0f : (float)(timescale * (double)n / total);
    }
}