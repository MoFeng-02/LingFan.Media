using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Avalonia;

/// <summary>
/// Skia 视频呈现器（Avalonia UI 层）。IVideoPresenter 的默认实现，复用 Avalonia 渲染管线的 SkiaSharp 实例。
/// </summary>
/// <remarks>
/// <para><b>关键原则</b>：不独立引用 SkiaSharp NuGet 包，通过 Avalonia 的 WriteableBitmap
/// 复用底层 SkiaSharp 渲染实例，避免版本冲突、原生库冲突和 AOT 部署问题。</para>
/// <para><b>线程模型</b>：</para>
/// <list type="bullet">
/// <item>WriteableBitmap 有线程亲缘性——<b>创建 / Lock 写入 / DrawImage 必须发生在同一线程</b>（Avalonia 渲染线程）。
/// 跨线程访问会抛 InvalidOperationException 致渲染线程崩溃，故位图绝不能在管线线程创建或写入。</item>
/// <item>本实现将帧像素拷贝与位图绘制解耦：<see cref="Present"/>（管线线程）仅把帧像素转换/拷贝进线程安全的
/// <c>_staging</c> 缓冲（跨线程只读借用，不碰 WriteableBitmap）；<see cref="Render"/>（渲染线程）在锁定内
/// 于<b>渲染线程</b>创建/更新 WriteableBitmap 并 DrawImage。两者经 <c>_gate</c> 同步，规避跨线程亲缘性。</item>
/// </list>
/// <para><b>异步策略</b>：全部同步（Present/Clear/Resize/Render 纯内存 + 像素拷贝；帧所有权归管线，
/// Present 完成后由管线 ReturnFrame，本类绝不 Dispose 帧）。无伪异步——void 方法体内无 await。</para>
/// <para><b>容错</b>：单帧异常（如 GPU 纹理回读失败）在 Present 内吞掉，绝不向上抛到管线线程击杀播放；
/// 不支持的帧格式跳过该帧。</para>
/// <para><b>AOT 兼容</b>：sealed 类，无反射；YUV->BGRA 用预计算只读 LUT（short[]，类型初始化期构造）。</para>
/// </remarks>
public sealed partial class SkiaVideoPresenter : IVideoPresenter
{
    private readonly object _gate = new();

    /// <summary>
    /// staging 缓冲池（<b>多缓冲 + 归还式所有权</b>）：
    /// <c>_free</c> 是空闲缓冲队列，<c>_pending</c> 是已写好、等待渲染线程取走的那一帧。
    /// 管线线程（Present）只从 <c>_free</c> 取缓冲写入；渲染线程（Render）取走 <c>_pending</c>
    /// 后<b>独占</b>它，直到像素拷贝完成才归还 <c>_free</c>。
    /// </summary>
    /// <remarks>
    /// <b>为何不能沿用双缓冲 ping-pong</b>：位图 <c>Lock()</c> 与像素拷贝必须留在 <c>_gate</c> 之外
    /// （<c>Lock()</c> 在 Android 上会等 GPU/合成器完成上一帧，被 vsync 节流，耗时可达一个刷新周期量级以上；
    /// 留在锁内会让管线线程阻塞等 vsync，呈现耗时显著抬高、帧率明显下降）。
    /// 但只有两块缓冲时，锁外的拷贝期间管线线程足足可以写满两帧 ——
    /// <b>Present #(n+2) 写的正是 Render #n 还在读的那一块</b>，于是半帧被覆写，画面花屏。
    /// <para>归还式所有权把缓冲的生命周期与「拷贝是否结束」绑定：渲染线程未归还前，
    /// Present 在结构上不可能拿到它。多缓冲（3+1）确保管线线程领先渲染线程时也只是丢帧，
    /// 而绝不会写坏正在上屏的像素。</para>
    /// </remarks>
    private readonly Queue<byte[]> _free = new();
    private byte[]? _pending;
    private int _pendingW;
    private int _pendingH;
    /// <summary>自由队列容量上限（不含正被渲染线程持有的那一块）。池容量有界，避免囤积显存级大数组。</summary>
    private const int MaxFreeBuffers = 3;
    /// <summary>尚未被渲染线程取走就被下一帧顶掉的帧数（渲染线程落后的直接度量）。</summary>
    private int _framesOverwritten;
    /// <summary>渲染线程独占持有（已取走、尚未归还）的缓冲数。只在 <c>_gate</c> 内增减。</summary>
    private int _inFlight;
    /// <summary>池空且在途而跳过的帧数（慢合成下避免每帧新租大数组的 LOH churn）。</summary>
    private int _framesPoolSkipped;
    /// <summary>因上一帧未被取走而<b>跳过转换直接丢弃</b>的帧数（省下的转换次数）。</summary>
    private int _framesSkipped;
    /// <summary><c>_pending</c> 落定的时刻，用于判定它是否已"太旧"必须刷新。</summary>
    private long _pendingTicks;
    /// <summary><c>_pending</c> 的保鲜窗口：在此窗口内未被取走则跳过本帧转换。
    /// 取 50ms（约等于1.5 个 30fps 帧距）：渲染线程按 ~66ms 间隔取帧，稳态可省掉约一半转换；
    /// 超过窗口则强制刷新，保证渲染线程卡住时画面不会永久定格。</summary>
    private static readonly long PendingFreshWindowTicks = Stopwatch.Frequency / 20;

    /// <summary>WriteableBitmap（仅在渲染线程创建/写入/绘制，规避线程亲缘性）。</summary>
    private WriteableBitmap? _bitmap;
    private int _bitmapW;
    private int _bitmapH;
    private global::Avalonia.Platform.PixelFormat _bitmapFormat = global::Avalonia.Platform.PixelFormat.Bgra8888;

    private int _targetW;
    private int _targetH;
    private float _scale = 1.0f;
    private bool _disposed;


    /// <summary>初始化 Skia 呈现器。可选注入日志器，用于暴露帧转换失败（避免静默白屏）。</summary>
    /// <param name="logger">可选日志器；为 null 时不记录。</param>
    public SkiaVideoPresenter(ILogger? logger = null)
    {
        _logger = logger;
        _diagLogger = logger;
    }

    /// <summary>宽高比模式。</summary>
    public AspectRatioMode AspectRatioMode { get; set; } = AspectRatioMode.Uniform;

    /// <summary>诊断访问：当前 WriteableBitmap（无帧时为 null）。</summary>
    internal WriteableBitmap? DebugBitmap => _bitmap;

    /// <inheritdoc/>
    public void Initialize(IRenderTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        _targetW = target.Width;
        _targetH = target.Height;
        _scale = target.Scale;
    }

    /// <summary>从自由队列取一块容量 大于等于 <paramref name="need"/> 的缓冲；无可用则新分配。
    /// 只在 <c>_gate</c> 内调用。容量不足的旧缓冲直接丢弃（尺寸变更才发生，罕见）。</summary>
    private byte[] RentBuffer(int need)
    {
        while (_free.Count > 0)
        {
            byte[] candidate = _free.Dequeue();
            if (candidate.Length >= need)
                return candidate;
        }
        return new byte[need];
    }

    /// <summary>把缓冲还给自由队列；超出 <see cref="MaxFreeBuffers"/> 即丢弃交由 GC，保证池容量有界。
    /// 只在 <c>_gate</c> 内调用，且调用者必须确保该缓冲已无任何读者。</summary>
    private void ReturnBuffer(byte[] buffer)
    {
        if (_free.Count < MaxFreeBuffers)
            _free.Enqueue(buffer);
    }
}
