using System.Runtime.InteropServices;
using LingFan.Media.Abstractions;

namespace AppleHeadlessProbe.Evidence;

/// <summary>
/// 视频帧观测器：挂在 <see cref="IMediaPlayer.VideoFrameAvailable"/> 上，负责三类记录——
/// 抽帧 PNG（含像素统计）、逐帧指标 CSV、可选的全片原始像素录制（CI 内 ffmpeg 合成完整播放录像）。
/// </summary>
/// <remarks>
/// <para>观测点在管线输出侧（渲染器 Present 之前），记录的是解码真实产物；
/// 抽帧经 <see cref="ProbeShared.FrameDumper"/> 转 RGBA 落 PNG，原始录制统一转 RGBA32 裸流，
/// 分辨率以首帧为准（中途变分辨率的素材会停止录制并在指标中注明，不静默错录）。</para>
/// <para>线程模型：事件在管线线程同步触发，本类内部串行处理，无需额外锁；
/// 文件写为同步 I/O（诊断路径刻意同步，避免帧生命周期跨 await 失效——帧资源仅回调内借用有效）。</para>
/// </remarks>
internal sealed class FrameEvidence : IDisposable
{
    private readonly string _framesDir;
    private readonly string _recordDir;
    private readonly int _saveEvery;
    private readonly int _maxSaved;
    private readonly bool _recordRaw;
    private readonly StreamWriter _metrics;

    private long _observed;
    private long _gpuFrames;
    private long _cpuFrames;
    private int _saved;
    private int _recorded;
    private int _recWidth;
    private int _recHeight;
    private bool _recResolutionChanged;
    private FileStream? _recStream;

    // 首帧像素统计（判据用：非零占比 + RGB 均值，识别全零/纯色的虚假通过）
    private double _firstNonZeroPct = -1;
    private double _firstMeanR, _firstMeanG, _firstMeanB;

    /// <summary>观测到的视频帧总数。</summary>
    public long Observed => Interlocked.Read(ref _observed);

    /// <summary>GPU 纹理帧数（零拷贝路径出帧）。</summary>
    public long GpuFrames => Interlocked.Read(ref _gpuFrames);

    /// <summary>CPU 软帧数（软拷贝路径出帧）。</summary>
    public long CpuFrames => Interlocked.Read(ref _cpuFrames);

    /// <summary>已落盘 PNG 张数。</summary>
    public int SavedPngCount => _saved;

    /// <summary>已录制原始帧数（--record-raw 时有效）。</summary>
    public int RecordedFrames => _recorded;

    /// <summary>录制分辨率（宽）；未录制为 0。</summary>
    public int RecordWidth => _recWidth;

    /// <summary>录制分辨率（高）；未录制为 0。</summary>
    public int RecordHeight => _recHeight;

    /// <summary>首帧非零像素占比（0~100；未观测到帧为 -1）。</summary>
    public double FirstFrameNonZeroPct => _firstNonZeroPct;

    /// <summary>首帧 RGB 均值（判据用；未观测到帧为全 0）。</summary>
    public (double R, double G, double B) FirstFrameMean => (_firstMeanR, _firstMeanG, _firstMeanB);

    /// <summary>构造帧观测器并创建输出目录与指标文件。</summary>
    /// <param name="evidenceDir">证据包根目录。</param>
    /// <param name="saveEvery">每 N 帧抽一张 PNG（首帧恒抽）。</param>
    /// <param name="maxSaved">PNG 张数上限（0=不限）。</param>
    /// <param name="recordRaw">是否逐帧录制 RGBA 裸流。</param>
    public FrameEvidence(string evidenceDir, int saveEvery, int maxSaved, bool recordRaw)
    {
        _framesDir = Path.Combine(evidenceDir, "frames");
        _recordDir = Path.Combine(evidenceDir, "record");
        _saveEvery = Math.Max(1, saveEvery);
        _maxSaved = maxSaved;
        _recordRaw = recordRaw;
        Directory.CreateDirectory(_framesDir);
        Directory.CreateDirectory(Path.Combine(evidenceDir, "logs"));
        _metrics = new StreamWriter(Path.Combine(evidenceDir, "logs", "frames.csv")) { AutoFlush = false };
        _metrics.WriteLine("index,pts_seconds,duration_ms,width,height,format,keyframe,wall_ms");
    }

    /// <summary>处理一帧：计数、写指标、按需抽帧与录制（帧只读借用，不 Dispose）。</summary>
    /// <param name="frame">管线输出的视频帧。</param>
    public void OnFrame(VideoFrame frame)
    {
        long n = Interlocked.Increment(ref _observed);
        if (frame.Resource is IGpuTextureResource) Interlocked.Increment(ref _gpuFrames);
        else Interlocked.Increment(ref _cpuFrames);
        _metrics.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{n},{frame.Timestamp.TotalSeconds:F6},{frame.Duration.TotalMilliseconds:F3},{frame.Width},{frame.Height},{frame.Format},{(frame.KeyFrame ? 1 : 0)},{Environment.TickCount64}"));

        bool wantPng = n == 1 || (n % _saveEvery == 0 && (_maxSaved == 0 || _saved < _maxSaved));
        if (wantPng)
        {
            ProbeShared.FrameDumper.DumpFrame(frame, (int)n, _framesDir, _maxSaved, printPixelStats: n == 1);
            _saved = ProbeShared.FrameDumper.DumpedCount;
        }

        if (n == 1)
            ComputeFirstFrameStats(frame);

        if (_recordRaw)
            Record(frame);
    }

    private void Record(VideoFrame frame)
    {
        // CPU 软帧直转；GPU 纹理帧经契约回读（诊断路径，允许同步等待 GPU）
        byte[]? rgba;
        int w = frame.Width, h = frame.Height;
        if (frame.Resource is ISoftwareFrameResource sw)
        {
            rgba = RgbaConverter.ToRgba(sw);
        }
        else if (frame.Resource is IGpuTextureResource gpu)
        {
            using var rb = gpu.ReadbackToCpu();
            rgba = RgbaConverter.BgraToRgba(rb.Data.Span, rb.Width * rb.Height);
            w = rb.Width; h = rb.Height;
        }
        else
        {
            return;
        }
        if (rgba is null)
            return;

        if (_recStream is null)
        {
            _recWidth = w;
            _recHeight = h;
            Directory.CreateDirectory(_recordDir);
            _recStream = new FileStream(Path.Combine(_recordDir, "playback.rgba"),
                FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20);
        }
        else if (w != _recWidth || h != _recHeight)
        {
            _recResolutionChanged = true;
            return; // 变分辨率素材：保持已录部分完整，不混入错误尺寸
        }

        _recStream.Write(rgba);
        _recorded++;
    }

    private void ComputeFirstFrameStats(VideoFrame frame)
    {
        byte[]? rgba;
        if (frame.Resource is ISoftwareFrameResource sw)
        {
            rgba = RgbaConverter.ToRgba(sw);
        }
        else if (frame.Resource is IGpuTextureResource gpu)
        {
            using var rb = gpu.ReadbackToCpu();
            rgba = RgbaConverter.BgraToRgba(rb.Data.Span, rb.Width * rb.Height);
        }
        else
        {
            return;
        }
        if (rgba is null || rgba.Length < 4) return;
        long pixels = rgba.Length / 4;
        long nonZero = 0;
        ulong sr = 0, sg = 0, sb = 0;
        for (long i = 0; i < pixels; i++)
        {
            int r = rgba[i * 4], g = rgba[i * 4 + 1], b = rgba[i * 4 + 2];
            if (r != 0 || g != 0 || b != 0) nonZero++;
            sr += (ulong)r; sg += (ulong)g; sb += (ulong)b;
        }
        _firstNonZeroPct = nonZero * 100.0 / pixels;
        _firstMeanR = (double)sr / pixels;
        _firstMeanG = (double)sg / pixels;
        _firstMeanB = (double)sb / pixels;
        Console.WriteLine($"[PIXEL] 首帧非零占比={_firstNonZeroPct:F1}% 均值(R,G,B)=({_firstMeanR:F1},{_firstMeanG:F1},{_firstMeanB:F1})");
    }

    /// <summary>录制是否因中途变分辨率而截断（写入判定备注）。</summary>
    public bool RecordingTruncated => _recResolutionChanged;

    /// <inheritdoc/>
    public void Dispose()
    {
        _metrics.Flush();
        _metrics.Dispose();
        _recStream?.Dispose();
        _recStream = null;
    }
}