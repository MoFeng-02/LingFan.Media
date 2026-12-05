namespace LingFan.Media.Backends.VLCNative;

/// <summary>
/// VLC Native 后端入口。持有自写 Apache-2.0 P/Invoke 驱动的 libvlc 引擎实例（全局初始化状态）。
/// </summary>
/// <remarks>
/// <para>DI 生命周期：Singleton。只持有 libvlc 引擎实例，不持有任何媒体/播放上下文，
/// 多播放器共享安全（每个 VLCNativeDemuxer 创建独立的 Media + MediaPlayer）。</para>
/// <para>构造函数和 Dispose 均为同步——libvlc 初始化/释放是快速原生调用，无 I/O 阻塞。</para>
/// <para>AOT 兼容：sealed 类，无反射。</para>
    /// <para>本后端为<b>回调式 CPU 帧</b>模型（<c>libvlc_video_set_callbacks</c> 经 lock/unlock 拿 BGRA 内存）。
    /// <c>EnableHardwareDecoding</c> 时注入 <c>--avcodec-hw=any</c>：有头走 D3D11VA 硬解 + 回拷 CPU BGRA；
    /// 无头（<c>--vout=dummy</c>）下 VLC 自动回退软解，帧仍以 CPU BGRA 交付。
    /// 零拷贝硬解由 MF/FFmpeg 主路径承担，本后端为通用回退。</para>
    /// <para>引擎绑定：用自写 <c>LibVlcInstance</c>（Apache-2.0）而非 LGPL 的 <c>LibVLC</c> 绑定，
    /// 避免 NativeAOT 静态链接触发的 LGPL 义务。</para>
    /// </remarks>
public sealed class VLCNativeBackend : IDisposable
{
    private readonly ILogger<VLCNativeBackend> _logger;
    private readonly LibVlcInstance _instance;
    private readonly VLCOptions _options;
    private bool _disposed;

    /// <summary>
    /// 初始化 <see cref="VLCNativeBackend"/> 的新实例。
    /// </summary>
    /// <param name="logger">日志器。</param>
    /// <param name="options">VLC 配置选项（来自 <c>LingFan.Media.Backends.VLCNative</c>）。</param>
    public VLCNativeBackend(ILogger<VLCNativeBackend> logger, VLCOptions options)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        ArgumentNullException.ThrowIfNull(options);
        _options = options;

        // 构造 libvlc 参数
        var args = new List<string>();
        // 无头兜底：禁止 VLC 打开原生视频窗口（不影响 SetVideoCallbacks 内存捕获路径）。
        if (options.Headless)
            args.Add("--vout=dummy");

        // 启用硬件解码时注入 --avcodec-hw=any；无头下 VLC 自动回退软解（见类文档），
        // 不按 Headless 强制 none，保留有头硬解。
        if (options.EnableHardwareDecoding)
            args.Add("--avcodec-hw=any");

        if (options.AdditionalOptions != null)
            args.AddRange(options.AdditionalOptions);

        _instance = args.Count > 0
            ? new LibVlcInstance(args)
            : new LibVlcInstance();

        _logger.LogDebug("VLC Native 后端初始化完成 (libvlc {Version})", _instance.Version);
    }

    /// <summary>
    /// 获取 libvlc 引擎实例（供 VLCNativeDemuxer 创建 Media/MediaPlayer 使用）。
    /// </summary>
    internal LibVlcInstance Instance => _instance;

    /// <summary>
    /// libvlc 版本字符串（诊断用）。
    /// </summary>
    public string Version => _instance.Version;

    /// <summary>
    /// 获取 VLC 配置选项（供 VLCNativeDemuxer 读取是否启用硬件解码等开关）。
    /// </summary>
    internal VLCOptions Options => _options;

    /// <summary>
    /// 释放 libvlc 引擎资源。
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            _instance.Dispose();
            _logger.LogDebug("VLC Native 后端资源释放完成");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "VLC Native 后端资源释放异常");
        }
    }
}
