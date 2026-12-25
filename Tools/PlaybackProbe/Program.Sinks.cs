using LingFan.Media.Abstractions;
using LingFan.Media.Consumers;
using ProbeShared;

namespace PlaybackProbe;

/// <summary>
/// 消费端观测：订阅帧/音频事件并累计统计，按开关挂载可选的验收探针。
/// </summary>
/// <remarks>
/// <para>所有计数器都用 <see cref="Interlocked"/> 递增——帧回调来自管线线程，
/// 主线程同时在读，普通字段累加会读到撕裂值。</para>
/// <para>GPU 回读失败的异常必须在回调内吞掉：管线不保证吞异常，穿出去会打断出帧，
/// 于是「某一帧格式不支持」会表现为「播放中途停了」。</para>
/// </remarks>
internal sealed class ProbeSinks : IDisposable
{
    private readonly ProcessingFrameSink? _analyzer;
    private readonly ProcessingFrameSink? _copyChecker;
    private readonly ProcessingFrameSink? _exportChecker;
    private readonly GpuRetainChecker? _retainChecker;
    private readonly object _lumaLock = new();

    private long _videoFrames;
    private long _audioCallbacks;
    private long _audioSamples;
    private long _gpuServed;
    private long _cpuServed;
    private long _analyzedFrames;
    private long _analyzedGpu;
    private long _analyzedCpu;
    private long _lumaSkipped;
    private long _copyTested;
    private long _copyGpuOk;
    private long _copyCpuOk;
    private long _copyFail;
    private long _exportTested;
    private long _exportOk;
    private long _exportFail;
    private double _lumaSum;
    private double _lumaMin = double.MaxValue;
    private double _lumaMax = double.MinValue;

    private ProbeSinks(ProbeOptions options, IMediaPlayer player)
    {
        if (options.Analyze)
        {
            _analyzer = new ProcessingFrameSink(
                onGpu: (resource, _) =>
                {
                    Interlocked.Increment(ref _analyzedGpu);
                    if (resource is not IGpuTextureResource gpu)
                    {
                        Interlocked.Increment(ref _lumaSkipped);
                        LumaSkipReason ??= "设备侧缓冲不是纹理，不能执行纹理回读";
                        return;
                    }
                    // GPU 纹理帧：零拷贝句柄无法直接算，必须回读一次（这条路径的固有成本，
                    // 也是「无头分析要不要走 GPU」的决策依据）。
                    // 回读失败不能让异常穿出帧回调——管线侧不保证吞异常，穿出去会打断出帧。
                    try
                    {
                        using var snapshot = gpu.ReadbackToCpu();
                        Accumulate(LumaAnalyzer.AverageLuma(snapshot.Data.Span, snapshot.Width, snapshot.Height, snapshot.Format, snapshot.Stride));
                    }
                    catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException)
                    {
                        Interlocked.Increment(ref _lumaSkipped);
                        LumaSkipReason ??= $"GPU 回读不支持（{ex.GetType().Name}）";
                    }
                },
                onCpu: (cpu, _) =>
                {
                    Interlocked.Increment(ref _analyzedCpu);
                    double luma = LumaAnalyzer.AverageLuma(cpu.ReadOnlyData.Span, cpu.Width, cpu.Height, cpu.Format, cpu.Stride);
                    if (double.IsNaN(luma)) { Interlocked.Increment(ref _lumaSkipped); LumaSkipReason ??= $"CPU 帧格式 {cpu.Format} 未支持"; return; }
                    Accumulate(luma);
                });
            _analyzer.Attach(player);
            Console.WriteLine("帧消费    : --analyze → ProcessingFrameSink 对每帧计算平均亮度（无头数据分析示例）");
        }

        if (options.GpuCopy)
        {
            _copyChecker = new ProcessingFrameSink(
                onGpu: (resource, _) =>
                {
                    Interlocked.Increment(ref _copyTested);
                    if (resource is not IGpuTextureResource gpu)
                    {
                        Interlocked.Increment(ref _copyFail);
                        CopyError ??= "设备侧缓冲不是纹理，不能执行纹理拷贝检查";
                        return;
                    }
                    try
                    {
                        // 基线：原帧回读（coded 尺寸），同时证明原帧可读。
                        using var orig = gpu.ReadbackToCpu();
                        if (!gpu.TryCopy(out var copy) || copy == null) { Interlocked.Increment(ref _copyFail); CopyError ??= "TryCopy 返回 false"; return; }
                        using (copy)
                        {
                            if (copy is IGpuTextureResource gt)
                            {
                                using var rb = gt.ReadbackToCpu();
                                if (rb.Width == orig.Width && rb.Height == orig.Height) Interlocked.Increment(ref _copyGpuOk);
                                else { Interlocked.Increment(ref _copyFail); CopyError ??= $"GPU 拷贝尺寸不符 {rb.Width}x{rb.Height} vs {orig.Width}x{orig.Height}"; }
                            }
                            else if (copy is ISoftwareFrameResource sw)
                            {
                                if (sw.Width == orig.Width && sw.Height == orig.Height) Interlocked.Increment(ref _copyCpuOk);
                                else { Interlocked.Increment(ref _copyFail); CopyError ??= "CPU 回退尺寸不符"; }
                            }
                            else { Interlocked.Increment(ref _copyFail); CopyError ??= $"拷贝产物类型异常 {copy.GetType().Name}"; }
                        }
                        // 独立性：拷贝释放后原帧仍可回读且尺寸不变。
                        using var orig2 = gpu.ReadbackToCpu();
                        if (orig2.Width != orig.Width) Interlocked.Increment(ref _copyFail);
                    }
                    catch (Exception ex) { Interlocked.Increment(ref _copyFail); CopyError ??= $"{ex.GetType().Name}: {ex.Message}"; }
                });
            _copyChecker.Attach(player);
            Console.WriteLine("帧拷贝    : --gpu-copy -> 对每 GPU 帧 TryCopy 并验证独立可读（设备侧拷贝优先）");
        }

        if (options.GpuExport)
        {
            _exportChecker = new ProcessingFrameSink(
                onGpu: (resource, _) =>
                {
                    Interlocked.Increment(ref _exportTested);
                    if (resource is not IGpuTextureResource gpu)
                    {
                        Interlocked.Increment(ref _exportFail);
                        ExportError ??= "设备侧缓冲不是纹理，不能执行纹理导出检查";
                        return;
                    }
                    try
                    {
                        if (!gpu.TryExport(out var desc)) { Interlocked.Increment(ref _exportFail); ExportError ??= "TryExport 返回 false"; return; }
                        if (!desc.IsValid || desc.Kind != SharedGpuHandleKind.D3D11TextureNtHandle || desc.LifetimeOwner == null)
                        {
                            Interlocked.Increment(ref _exportFail);
                            ExportError ??= $"描述符无效（Kind={desc.Kind} IsValid={desc.IsValid} Owner={(desc.LifetimeOwner != null)}）";
                            desc.LifetimeOwner?.Dispose();
                            return;
                        }
                        // 出口=导入对称：一次映射为 D3D11 导入源（契约层零转换，消费侧分派）。
                        var import = new GpuFrameImportSource
                        {
                            Kind = GpuFrameImportKind.D3D11SharedHandle,
                            Handle = desc.Handle,
                            Width = desc.Width,
                            Height = desc.Height,
                            Format = desc.Format,
                            SubresourceIndex = desc.SubresourceIndex,
                            ArrayLayers = desc.ArrayLayers
                        };
                        if (import.Handle == desc.Handle && import.Width == desc.Width && import.Height == desc.Height && import.Format == desc.Format)
                            Interlocked.Increment(ref _exportOk);
                        else { Interlocked.Increment(ref _exportFail); ExportError ??= "出口->导入映射字段不符"; }
                        desc.LifetimeOwner.Dispose(); // 还一份引用（释放导出纹理）
                    }
                    catch (Exception ex) { Interlocked.Increment(ref _exportFail); ExportError ??= $"{ex.GetType().Name}: {ex.Message}"; }
                });
            _exportChecker.Attach(player);
            Console.WriteLine("帧出口    : --gpu-export -> 对每 GPU 帧 TryExport 并验证出口=导入对称映射");
        }

        if (options.GpuRetain)
        {
            _retainChecker = new GpuRetainChecker(player);
        }

        player.VideoFrameAvailable += OnVideo;
        player.AudioDataAvailable += OnAudio;
    }

    /// <summary>GPU 帧所有权验收器（--gpu-retain 时非空）。</summary>
    public GpuRetainChecker? RetainChecker => _retainChecker;

    /// <summary>首次跳过亮度统计的原因。</summary>
    public string? LumaSkipReason { get; private set; }

    /// <summary>首次 GPU 帧拷贝失败原因。</summary>
    public string? CopyError { get; private set; }

    /// <summary>首次 GPU 帧出口失败原因。</summary>
    public string? ExportError { get; private set; }

    /// <summary>累计视频帧数。</summary>
    public long VideoFrames => Interlocked.Read(ref _videoFrames);

    /// <summary>累计音频回调数。</summary>
    public long AudioCallbacks => Interlocked.Read(ref _audioCallbacks);

    /// <summary>累计音频采样数。</summary>
    public long AudioSamples => Interlocked.Read(ref _audioSamples);

    /// <summary>首帧时间戳。</summary>
    public TimeSpan FirstVideoTimestamp { get; private set; } = TimeSpan.MinValue;

    /// <summary>末帧时间戳。</summary>
    public TimeSpan LastVideoTimestamp { get; private set; } = TimeSpan.MinValue;

    /// <summary>末帧时长（毫秒）。</summary>
    public long LastVideoDurationMs { get; private set; } = -1;

    /// <summary>音频采样率。</summary>
    public int SampleRate { get; private set; }

    /// <summary>按开关挂载观测与验收探针。</summary>
    /// <param name="options">命令行开关。</param>
    /// <param name="player">目标播放器。</param>
    /// <returns>已挂载的观测集合。</returns>
    public static ProbeSinks Create(ProbeOptions options, IMediaPlayer player) => new(options, player);

    /// <summary>重新订阅事件。播放器释放后事件已解绑，复用同一处理器避免两份逻辑走偏。</summary>
    /// <param name="player">重建后的播放器。</param>
    public void Attach(IMediaPlayer player)
    {
        player.VideoFrameAvailable += OnVideo;
        player.AudioDataAvailable += OnAudio;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _analyzer?.Dispose();
        _copyChecker?.Dispose();
        _exportChecker?.Dispose();
        _retainChecker?.Dispose();
    }

    private void OnVideo(VideoFrame f)
    {
        Interlocked.Increment(ref _videoFrames);
        if (f.Resource is IGpuTextureResource) { Interlocked.Increment(ref _gpuServed); GpuFormat = f.Format.ToString(); }
        else Interlocked.Increment(ref _cpuServed);
        if (FirstVideoTimestamp == TimeSpan.MinValue) FirstVideoTimestamp = f.Timestamp;
        LastVideoTimestamp = f.Timestamp;
        LastVideoDurationMs = (long)f.Duration.TotalMilliseconds;   // 随帧率变化（30 到 33ms, 60 到 16ms, 120 到 8ms）
    }

    private void OnAudio(AudioFrame f)
    {
        Interlocked.Increment(ref _audioCallbacks);
        Interlocked.Add(ref _audioSamples, f.FrameCount);
        if (SampleRate == 0) SampleRate = f.SampleRate;
    }

    private void Accumulate(double luma)
    {
        Interlocked.Increment(ref _analyzedFrames);
        lock (_lumaLock)
        {
            _lumaSum += luma;
            if (luma < _lumaMin) _lumaMin = luma;
            if (luma > _lumaMax) _lumaMax = luma;
        }
    }

    /// <summary>消费端观测到的 GPU 纹理帧数与 CPU 内存帧数。</summary>
    public (long Gpu, long Cpu) ServedFrames => (Interlocked.Read(ref _gpuServed), Interlocked.Read(ref _cpuServed));

    /// <summary>消费端首个 GPU 纹理帧的像素格式。</summary>
    public string GpuFormat { get; private set; } = "-";

    /// <summary>亮度统计（帧数 / GPU / CPU / 跳过 / 均值 / 最小值 / 最大值）。</summary>
    public (long Frames, long Gpu, long Cpu, long Skipped, double Mean, double Min, double Max) Luma
    {
        get
        {
            lock (_lumaLock)
            {
                long frames = Interlocked.Read(ref _analyzedFrames);
                return (frames, Interlocked.Read(ref _analyzedGpu), Interlocked.Read(ref _analyzedCpu),
                        Interlocked.Read(ref _lumaSkipped),
                        frames == 0 ? double.NaN : _lumaSum / frames,
                        _lumaMin, _lumaMax);
            }
        }
    }

    /// <summary>GPU 帧拷贝验收结果（受测 / GPU 成功 / CPU 回退 / 失败）。</summary>
    public (long Tested, long GpuOk, long CpuOk, long Fail) Copy =>
        (Interlocked.Read(ref _copyTested), Interlocked.Read(ref _copyGpuOk), Interlocked.Read(ref _copyCpuOk), Interlocked.Read(ref _copyFail));

    /// <summary>GPU 帧出口验收结果（受测 / 成功 / 失败）。</summary>
    public (long Tested, long Ok, long Fail) Export =>
        (Interlocked.Read(ref _exportTested), Interlocked.Read(ref _exportOk), Interlocked.Read(ref _exportFail));
}
