using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.FFmpeg.Interop;

namespace LingFan.Media.Backends.FFmpeg.Audio;

/// <summary>
/// 基于 FFmpeg avfilter <c>atempo</c> 的保音调音频时间拉伸引擎（倍速播放）。
/// 实现 <see cref="IAudioTimeStretch"/>：1->N，输出帧按原始媒体时间打标，供管线逐帧喂主时钟与输出。
/// </summary>
/// <remarks>
/// <para>滤镜图：<c>abuffer(flt) -&gt; atempo(rate) -&gt; abuffersink(flt)</c>，内部统一交织 float 处理，
/// 输入/输出按会话采样格式（S16/S32/F32）转换。atempo 单滤镜范围 0.5~2.0，超范围自动串联。</para>
/// <para>纯 CPU 同步原生调用，无 I/O、无 async。单线程（音频管线线程）使用，非线程安全。</para>
/// <para>能力自报：avfilter 未加载或 atempo 缺席时 <see cref="IsAvailable"/> 为 false，调用方回退已披露限制。</para>
/// </remarks>
public sealed unsafe class FFmpegAudioTimeStretch : IAudioTimeStretch
{
    private int _sampleRate;
    private int _channels;
    private SampleFormat _format;
    private double _rate = 1.0;
    private bool _graphDirty = true;
    private bool _configured;

    private AVFilterGraph* _graph;
    private AVFilterContext* _src;
    private AVFilterContext* _sink;
    private AVFrame* _inFrame;
    private AVFrame* _outFrame;

    private static readonly int EAGAIN = FF.AVERROR(FF.EAGAIN);

    // 原始媒体时间游标：输出帧按输入 PTS 锚定（Duration = 输出样本数/采样率 * Rate），
    // 使管线逐帧 SyncTo 仍按原始媒体进度推进，而输出按实时消耗拉伸样本 -> 提交节奏 = Rate。
    private TimeSpan _outMedia;

    /// <summary>初始化引擎（确保 FFmpeg 原生已加载，幂等）。</summary>
    public FFmpegAudioTimeStretch()
    {
        try { FF.Initialize(null); } catch { /* 能力自报兜底：IsAvailable 反映 */ }
    }

    /// <inheritdoc />
    public bool IsAvailable
    {
        get
        {
            if (!FF.HasAvfilter) return false;
            return FF.avfilter_get_by_name("atempo") != null
                && FF.avfilter_get_by_name("abuffer") != null
                && FF.avfilter_get_by_name("abuffersink") != null;
        }
    }

    /// <inheritdoc />
    public double Rate
    {
        get => _rate;
        set
        {
            if (!double.IsFinite(value) || value < AudioPlaybackRate.Minimum || value > AudioPlaybackRate.Maximum)
                throw new ArgumentOutOfRangeException(nameof(value), value,
                    $"拉伸倍速必须在 {AudioPlaybackRate.Minimum} 到 {AudioPlaybackRate.Maximum} 之间。");
            if (Math.Abs(value - _rate) < 1e-6) return;
            _rate = value;
            _graphDirty = true; // atempo 比率变化须重建图
        }
    }

    /// <inheritdoc />
    public void Configure(int sampleRate, int channels, SampleFormat format)
    {
        if (sampleRate <= 0 || channels <= 0) return;
        if (_configured && _sampleRate == sampleRate && _channels == channels && _format == format) return;
        _sampleRate = sampleRate;
        _channels = channels;
        _format = format;
        _configured = true;
        _graphDirty = true;
    }

    /// <inheritdoc />
    public IReadOnlyList<AudioFrame> Process(AudioFrame frame)
    {
        if (Math.Abs(_rate - 1.0) < 1e-6 || !IsAvailable)
        {
            // 直通帧的所有权已交给本方法，调用方持有返回帧。
            _outMedia = frame.Timestamp + frame.Duration;
            return new[] { frame };
        }

        bool handedOff = false;
        try
        {
            Configure(frame.SampleRate, frame.Channels, frame.SampleFormat);
            EnsureGraph();

            int frameCount = frame.FrameCount;
            var floats = new float[frameCount * _channels];
            DecodeToFloat(frame.Data.Span, _format, floats);
            frame.Dispose(); // 接管输入所有权
            handedOff = true;

            var result = new List<AudioFrame>(2);
            fixed (float* fp = floats)
            {
                FillInputFrame(fp, frameCount);
                int ret = FF.av_buffersrc_add_frame_flags(_src, _inFrame, 0);
                if (ret < 0) throw new InvalidOperationException($"av_buffersrc_add_frame_flags 失败: {ret}");
                PullOutput(result);
            }
            return result;
        }
        catch
        {
            // 输入帧的所有权已转移给本方法：任何失败路径都必须归还，否则原生缓冲泄漏。
            if (!handedOff) frame.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<AudioFrame> Flush()
    {
        var result = new List<AudioFrame>(1);
        if (_graph == null || Math.Abs(_rate - 1.0) < 1e-6) return result;
        // null 帧通知 EOF，冲刷 atempo 内部尾巴；冲刷后滤镜图释放，后续 Process 按需重建，时间锚点由 Reanchor 重设。
        int ret = FF.av_buffersrc_add_frame_flags(_src, null, 0);
        if (ret < 0) throw new InvalidOperationException($"av_buffersrc_add_frame_flags 冲刷失败: {ret}");
        PullOutput(result);
        FreeGraph();
        return result;
    }

    /// <inheritdoc />
    public void Reanchor(TimeSpan nextInputTimestamp)
    {
        FreeGraph();
        _outMedia = nextInputTimestamp;
        _graphDirty = true;
    }

    /// <inheritdoc />
    public IReadOnlyList<AudioFrame> ChangeRate(double rate)
    {
        if (!double.IsFinite(rate) || rate < AudioPlaybackRate.Minimum || rate > AudioPlaybackRate.Maximum)
            throw new ArgumentOutOfRangeException(nameof(rate), rate, "倍速超出支持范围。");
        var tail = Flush();
        FreeGraph();
        _rate = rate;
        _graphDirty = true;
        return tail;
    }

    /// <inheritdoc />
    public void Reset()
    {
        FreeGraph();
        _outMedia = TimeSpan.Zero;
        _graphDirty = true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        FreeGraph();
        if (_inFrame != null) { AVFrame* p = _inFrame; FF.av_frame_free(&p); _inFrame = null; }
        if (_outFrame != null) { AVFrame* p = _outFrame; FF.av_frame_free(&p); _outFrame = null; }
    }

    private void PullOutput(List<AudioFrame> result)
    {
        while (true)
        {
            int ret = FF.av_buffersink_get_frame(_sink, _outFrame);
            if (ret < 0)
            {
                // EAGAIN/EOF 是当前没有更多输出；其他负值是滤镜图故障，必须显式失败，
                // 否则真实拉伸错误会被静默转成音频缺口。
                if (ret == EAGAIN || ret == FF.AVERROR_EOF) break;
                throw new InvalidOperationException($"av_buffersink_get_frame 失败: {ret}");
            }
            int n = _outFrame->nb_samples;
            if (n > 0)
            {
                var floats = new float[n * _channels];
                Marshal.Copy((IntPtr)_outFrame->data[0], floats, 0, floats.Length);
                var pcm = new byte[n * _channels * BytesPerSample(_format)];
                EncodeFromFloat(floats, _format, pcm);

                // 原始媒体时间打标：输出物理时长 * Rate = 其代表的原始媒体跨度
                var dur = TimeSpan.FromTicks((long)(n * (double)TimeSpan.TicksPerSecond / _sampleRate * _rate));
                var ts = _outMedia;
                _outMedia += dur;
                result.Add(new AudioFrame(pcm, _sampleRate, _channels, _format, ts, dur, n));
            }
            FF.av_frame_unref(_outFrame);
        }
    }

    private void FillInputFrame(float* fp, int frameCount)
    {
        FF.av_frame_unref(_inFrame);
        _inFrame->format = (int)AVSampleFormat.AV_SAMPLE_FMT_FLT;
        _inFrame->sample_rate = _sampleRate;
        _inFrame->nb_samples = frameCount;
        FF.av_channel_layout_default(&_inFrame->ch_layout, _channels);
        _inFrame->time_base = new AVRational { num = 1, den = _sampleRate };
        _inFrame->pts = 0;
        int ret = FF.av_frame_get_buffer(_inFrame, 0);
        if (ret < 0) throw new InvalidOperationException($"av_frame_get_buffer 失败: {ret}");
        new ReadOnlySpan<float>(fp, frameCount * _channels).CopyTo(new Span<float>((void*)_inFrame->data[0], frameCount * _channels));
    }

    private void EnsureGraph()
    {
        if (!_graphDirty && _graph != null) return;
        FreeGraph();

        _graph = FF.avfilter_graph_alloc();
        if (_graph == null) throw new InvalidOperationException("avfilter_graph_alloc 失败");

        var layout = new AVChannelLayout();
        FF.av_channel_layout_default(&layout, _channels);
        byte* buf = stackalloc byte[64];
        FF.av_channel_layout_describe(&layout, buf, (UIntPtr)64);
        string layoutStr = Marshal.PtrToStringUTF8((IntPtr)buf) ?? $"{_channels}c";

        string srcArgs = string.Create(CultureInfo.InvariantCulture,
            $"sample_rate={_sampleRate}:sample_fmt=flt:channel_layout={layoutStr}:time_base=1/{_sampleRate}");

        AVFilterContext* src = null, sink = null;
        int ret = FF.avfilter_graph_create_filter(&src, FF.avfilter_get_by_name("abuffer"), "in", srcArgs, null, _graph);
        if (ret < 0) throw new InvalidOperationException($"abuffer 创建失败: {ret}");
        ret = FF.avfilter_graph_create_filter(&sink, FF.avfilter_get_by_name("abuffersink"), "out", null, null, _graph);
        if (ret < 0) throw new InvalidOperationException($"abuffersink 创建失败: {ret}");

        // atempo 串联（单滤镜 0.5~2.0）
        AVFilterContext* prev = src;
        int pad = 0;
        foreach (var step in FactorTempo(_rate))
        {
            AVFilterContext* tempo = null;
            string args = step.ToString("0.######", CultureInfo.InvariantCulture);
            ret = FF.avfilter_graph_create_filter(&tempo, FF.avfilter_get_by_name("atempo"), $"tempo{pad}", args, null, _graph);
            if (ret < 0) throw new InvalidOperationException($"atempo 创建失败: {ret}");
            ret = FF.avfilter_link(prev, 0, tempo, 0);
            if (ret < 0) throw new InvalidOperationException($"avfilter_link 失败: {ret}");
            prev = tempo;
            pad++;
        }
        ret = FF.avfilter_link(prev, 0, sink, 0);
        if (ret < 0) throw new InvalidOperationException($"avfilter_link(sink) 失败: {ret}");

        ret = FF.avfilter_graph_config(_graph, null);
        if (ret < 0) throw new InvalidOperationException($"avfilter_graph_config 失败: {ret}");

        _src = src;
        _sink = sink;
        if (_inFrame == null) _inFrame = FF.av_frame_alloc();
        if (_outFrame == null) _outFrame = FF.av_frame_alloc();
        _graphDirty = false;
    }

    internal static IEnumerable<double> FactorTempo(double rate)
    {
        // 把任意倍率分解为若干 [0.5,2.0] 步（atempo 单滤镜合法范围）
        var steps = new List<double>();
        double r = rate;
        while (r > 2.0) { steps.Add(2.0); r /= 2.0; }
        while (r < 0.5) { steps.Add(0.5); r /= 0.5; }
        if (Math.Abs(r - 1.0) > 1e-6) steps.Add(r);
        if (steps.Count == 0) steps.Add(1.0);
        return steps;
    }

    private void FreeGraph()
    {
        if (_graph != null)
        {
            AVFilterGraph* g = _graph;
            FF.avfilter_graph_free(&g);
            _graph = null;
        }
        _src = null;
        _sink = null;
    }

    private static int BytesPerSample(SampleFormat fmt) => fmt switch
    {
        SampleFormat.S16 => 2,
        SampleFormat.S32 => 4,
        _ => 4,
    };

    internal static void DecodeToFloat(ReadOnlySpan<byte> pcm, SampleFormat fmt, Span<float> dest)
    {
        // 源缓冲长度可能含对齐填充（交错零拷贝帧按 linesize[0] 映射），有效样本数以 dest 为准；
        // 按 dest 长度截取，避免把填充字节当作样本写入而越界。
        switch (fmt)
        {
            case SampleFormat.S16:
                var s16 = MemoryMarshal.Cast<byte, short>(pcm);
                int n16 = Math.Min(s16.Length, dest.Length);
                for (int i = 0; i < n16; i++) dest[i] = s16[i] / 32768f;
                break;
            case SampleFormat.S32:
                var s32 = MemoryMarshal.Cast<byte, int>(pcm);
                int n32 = Math.Min(s32.Length, dest.Length);
                for (int i = 0; i < n32; i++) dest[i] = s32[i] / 2147483648f;
                break;
            default:
                var f32 = MemoryMarshal.Cast<byte, float>(pcm);
                f32.Slice(0, Math.Min(f32.Length, dest.Length)).CopyTo(dest);
                break;
        }
    }

    internal static void EncodeFromFloat(ReadOnlySpan<float> samples, SampleFormat fmt, Span<byte> dest)
    {
        switch (fmt)
        {
            case SampleFormat.S16:
                var d16 = MemoryMarshal.Cast<byte, short>(dest);
                for (int i = 0; i < samples.Length; i++)
                    d16[i] = (short)Math.Clamp(samples[i] * 32767f, short.MinValue, short.MaxValue);
                break;
            case SampleFormat.S32:
                var d32 = MemoryMarshal.Cast<byte, int>(dest);
                for (int i = 0; i < samples.Length; i++)
                    d32[i] = samples[i] >= 1f ? int.MaxValue : samples[i] <= -1f ? int.MinValue : (int)(samples[i] * 2147483647f);
                break;
            default:
                samples.CopyTo(MemoryMarshal.Cast<byte, float>(dest));
                break;
        }
    }
}
