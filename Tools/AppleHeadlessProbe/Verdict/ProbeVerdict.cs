using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppleHeadlessProbe.Verdict;

/// <summary>
/// 探针最终判定（verdict.json 的数据模型；CI 门禁读 pass 字段，人读 checks/reasons）。
/// </summary>
/// <remarks>
/// 判据口径与探针家族一致：像素级验收不虚报通过——帧数达标之外，首帧必须含真实像素
/// （非零占比阈值 + 排除 YUV 全零映射出的纯色），且播放须自然 Ended、无致命错误。
/// </remarks>
internal sealed record ProbeVerdict
{
    /// <summary>总判定（全部检查通过才 true）。</summary>
    [JsonPropertyName("pass")]
    public required bool Pass { get; init; }

    /// <summary>逐项检查（名称 -> 是否通过）。</summary>
    [JsonPropertyName("checks")]
    public required IReadOnlyDictionary<string, bool> Checks { get; init; }

    /// <summary>未通过项的原因（人读；全过时为空数组）。</summary>
    [JsonPropertyName("reasons")]
    public required IReadOnlyList<string> Reasons { get; init; }

    /// <summary>观测视频帧总数。</summary>
    [JsonPropertyName("video_frames")]
    public long VideoFrames { get; init; }

    /// <summary>GPU 纹理帧数（零拷贝路径出帧；0 表示全程走 CPU 兜底）。</summary>
    [JsonPropertyName("gpu_frames")]
    public long GpuFrames { get; init; }

    /// <summary>CPU 软帧数（软拷贝路径出帧）。</summary>
    [JsonPropertyName("cpu_frames")]
    public long CpuFrames { get; init; }

    /// <summary>观测音频回调总数。</summary>
    [JsonPropertyName("audio_callbacks")]
    public long AudioCallbacks { get; init; }

    /// <summary>丢帧计数（播放器口径）。</summary>
    [JsonPropertyName("dropped_frames")]
    public long DroppedFrames { get; init; }

    /// <summary>播放时长（秒，播放器 Duration 口径；未知为 0）。</summary>
    [JsonPropertyName("duration_seconds")]
    public double DurationSeconds { get; init; }

    /// <summary>抽帧 PNG 张数。</summary>
    [JsonPropertyName("saved_png")]
    public int SavedPng { get; init; }

    /// <summary>原始录制帧数（未开启录制为 0）。</summary>
    [JsonPropertyName("recorded_frames")]
    public int RecordedFrames { get; init; }

    /// <summary>原始录制宽度（像素；未录制为 0）。</summary>
    [JsonPropertyName("record_width")]
    public int RecordWidth { get; init; }

    /// <summary>原始录制高度（像素；未录制为 0）。</summary>
    [JsonPropertyName("record_height")]
    public int RecordHeight { get; init; }

    /// <summary>首帧非零像素占比（0~100；未观测为 -1）。</summary>
    [JsonPropertyName("first_frame_nonzero_pct")]
    public double FirstFrameNonZeroPct { get; init; }

    /// <summary>首帧 R 均值。</summary>
    [JsonPropertyName("first_frame_mean_r")]
    public double FirstFrameMeanR { get; init; }

    /// <summary>首帧 G 均值。</summary>
    [JsonPropertyName("first_frame_mean_g")]
    public double FirstFrameMeanG { get; init; }

    /// <summary>首帧 B 均值。</summary>
    [JsonPropertyName("first_frame_mean_b")]
    public double FirstFrameMeanB { get; init; }

    /// <summary>备注（如录制截断、超时等非门禁性事实）。</summary>
    [JsonPropertyName("notes")]
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>把判定写入 verdict.json（源生成序列化，AOT 合规）。</summary>
    /// <param name="path">输出文件路径。</param>
    public void WriteTo(string path)
    {
        File.WriteAllText(path, JsonSerializer.Serialize(this, Evidence.ProbeJsonContext.Default.ProbeVerdict));
    }
}