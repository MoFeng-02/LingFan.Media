using LingFan.Media.Renderers.D3D11.Shaders;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace LingFan.Media.Renderers.D3D11;

/// <summary>
/// D3D11 共享表面源：把视频帧渲染进一块<b>可被宿主 Avalonia 合成器直接导入</b>的
/// 跨设备共享 D3D11 纹理（keyed mutex 保护），从而实现「无空域、纯控件级」的 GPU 上屏。
/// </summary>
/// <remarks>
/// <para><b>这是共享表面路径中唯一碰 D3D11 具体 API 的地方</b>。其余层（Avalonia <c>CompositionVideoRenderer</c>）
/// 只看到 <see cref="SharedGpuSurfaceDescriptor"/>（共享句柄 + 互斥键），<b>不引用任何 GPU 库</b>，
/// 从而不绑定具体 GPU。</para>
/// <para><b>零拷贝路径</b>：解码侧 GPU 硬解（FFmpeg D3D11VA / MF DXVA）产出的 NV12/BGRA 纹理，
/// 经 <see cref="D3D11ShaderPipeline"/> 做 YUV->RGB + GPU 缩放后写入共享纹理 RTV；
/// 共享纹理由宿主 Avalonia 合成器直接采样上屏，<b>无 CPU 回读、无独占 HWND/空域</b>。</para>
/// <para><b>keyed mutex 握手（与 Avalonia GpuInterop 官方样例 D3DDemo 一致）</b>：</para>
/// <list type="bullet">
/// <item>生产者：<c>AcquireSync(0)</c> → 写 → <c>ReleaseSync(1)</c>；</item>
/// <item>消费者（Avalonia）：<c>UpdateWithKeyedMutexAsync(img, acquire=1, release=0)</c>
/// → <c>AcquireSync(1)</c> 采样 → <c>ReleaseSync(0)</c>。</item>
/// </list>
/// <para>故 <see cref="ConsumerAcquireKey"/>=<c>1</c>、<see cref="ConsumerReleaseKey"/>=<c>0</c>；
/// 生产者固定以 <c>0</c> 取锁、以 <c>1</c> 释放。互斥键恒小于等于 UInt32.MaxValue，适配
/// <c>UpdateWithKeyedMutexAsync</c> 的 <c>UInt32</c> 形参。</para>
/// <para><b>异步策略</b>：<see cref="TryWriteFrame"/> 同步——GPU 命令提交无真实 I/O await，
/// 补 async 即伪异步；且用<b>有限超时</b>裸 vtable <c>AcquireSync</c>，超时即丢帧，绝不阻塞管线线程。</para>
/// <para><b>线程</b>：由管线线程调用；共享 D3D11 设备已开启多线程保护（见 <see cref="D3D11MultithreadInterop"/>），
/// 且 keyed mutex 负责与 Avalonia 合成线程的跨设备同步。</para>
/// <para><b>AOT 兼容</b>：sealed 类，裸 vtable 互操作，无反射。</para>
/// </remarks>
internal sealed partial class D3D11SharedSurfaceSource : ISharedGpuSurfaceSource
{
    // keyed mutex 键（恒等关系，与官方样例握手一一对应）
    // 生产者取锁键 = 消费者释放键 = 0；生产者释放键 = 消费者取锁键 = 1。
    private const ulong ProducerAcquireKey = 0;
    private const ulong ProducerReleaseKey = 1;

    // 取锁超时：一个刷新周期量级。超时视为消费方未归还，直接丢帧而不阻塞管线线程。
    private const int AcquireTimeoutMs = 16;

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly ILogger<D3D11SharedSurfaceSource> _logger;
    private readonly D3D11ShaderPipeline _pipeline;
    private AspectRatioMode _scaleMode = AspectRatioMode.Uniform;

    // 共享纹理及其派生资源（尺寸变化时整体重建，见 EnsureSharedTexture）
    private ID3D11Texture2D? _sharedTexture;
    private ID3D11RenderTargetView? _renderTargetView;
    private IDXGIKeyedMutex? _keyedMutex;
    private IntPtr _kmPtr;
    private DxgiKeyedMutexInterop.AcquireSyncFn? _acquire;
    private DxgiKeyedMutexInterop.ReleaseSyncFn? _release;
    private nint _sharedHandle;

    private int _texW, _texH;
    private ulong _version;
    private bool _disposed;

    /// <summary>
    /// 初始化 <see cref="D3D11SharedSurfaceSource"/> 的新实例。
    /// </summary>
    /// <param name="device">共享 D3D11 设备（不由本类释放）。</param>
    /// <param name="context">共享 D3D11 设备上下文（不由本类释放）。</param>
    /// <param name="logger">日志。</param>
    internal D3D11SharedSurfaceSource(
        ID3D11Device device, ID3D11DeviceContext context, ILogger<D3D11SharedSurfaceSource> logger)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _pipeline = new D3D11ShaderPipeline(_device, _context);
    }

    /// <summary>软帧/硬解帧宽高比缩放模式（契约层 <see cref="AspectRatioMode"/>）。默认 <see cref="AspectRatioMode.Uniform"/>（信箱）。</summary>
    public AspectRatioMode ScaleMode
    {
        get => _scaleMode;
        set => _scaleMode = value;
    }

    /// <inheritdoc/>
    public SharedGpuHandleKind HandleKind => SharedGpuHandleKind.D3D11TextureGlobalSharedHandle;

    /// <inheritdoc/>
    public ulong ConsumerAcquireKey => ProducerReleaseKey;

    /// <inheritdoc/>
    public ulong ConsumerReleaseKey => ProducerAcquireKey;

    /// <inheritdoc/>
    public SharedGpuSyncMode SyncMode => SharedGpuSyncMode.KeyedMutex;

    /// <inheritdoc/>
    public SharedGpuSemaphorePair? Semaphores => null;

    /// <inheritdoc/>
    public bool TryWriteFrame(VideoFrame frame, out SharedGpuSurfaceDescriptor descriptor)
    {
        try
        {
            return TryWriteFrameCore(frame, out descriptor);
        }
        catch (OperationCanceledException)
        {
            // 取消是管线优雅退出的信号，语义上不是「本帧写不进去」——继续上抛。
            throw;
        }
        catch (Exception ex)
        {
            // 契约（ISharedGpuSurfaceSource.TryWriteFrame）：失败返回 false 属正常降级路径，
            // 不应抛异常打断管线。EnsureSharedTexture / Present* 的 COMException 在此收拢为丢帧。
            _logger.LogWarning(ex, "D3D11 共享表面写入失败，丢弃本帧。");
            descriptor = default;
            return false;
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        ReleaseSharedTexture();
        _pipeline.Dispose();
    }
}
