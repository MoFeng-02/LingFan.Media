using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Avalonia;

// Render 渲染路径职责段（部分类，按职责拆分，编译期等价）：临界区取帧、像素上传、目标矩形与绘制。
public sealed partial class SkiaVideoPresenter
{

    /// <inheritdoc/>
    public void Render(DrawingContext drawingContext)
    {
        ArgumentNullException.ThrowIfNull(drawingContext);
        if (_disposed)
            return;

        long renderStart = Stopwatch.GetTimestamp();
        long nowTs = renderStart;
        long gap = _lastRenderTs == 0 ? 0 : nowTs - _lastRenderTs;
        _lastRenderTs = nowTs;

        // 阶段 1（临界区，必须极短）
        // 仅做「取走待渲染帧」。绝不在锁内调用 WriteableBitmap.Lock()：
        // 它在 Android 上会等待 GPU/合成器完成上一帧（被 vsync 节流，耗时可达刷新周期量级以上），
        // 一旦留在锁内，管线线程的 Present 就会阻塞等 vsync —— 呈现耗时会大幅抬高、
        // 帧率显著下降。
        byte[]? snapshot = null;
        int sw = 0, sh = 0;
        lock (_gate)
        {
            if (_pending is not null && _pendingW > 0 && _pendingH > 0)
            {
                // 取走待渲染帧：此后渲染线程独占该缓冲，Present 拿不到它（只能从 _free 取），
                // 直到阶段 2 结束显式归还。这是消除半帧覆写的根本保证。
                snapshot = _pending;
                _pending = null;
                _inFlight++;
                sw = _pendingW;
                sh = _pendingH;
            }
        }

        // 阶段 2（锁外）
        // 位图创建、Lock、像素拷贝均在此完成。此时 Present 不受阻塞，可继续写后续帧到
        // _free 提供的其它缓冲。（渲染线程独占 snapshot，Present 结构上取不到它，故无需加锁。）
        if (snapshot is not null)
        {
            // FP-RENDER：渲染线程实际拷进位图的 snapshot 字节。与同帧 [FP-PRESENT] 的 stg 逐字节比对：
            // 一致 则 渲染线程拿到的就是本帧刚写出的内容（缓冲所有权独占，未被任何人覆写）；
            // 不一致 则 该缓冲在渲染线程取走前已被后续 Present 顶掉（渲染线程落后于管线，表现为跳帧）。
            // 注意：在新模型下失配只可能是「跳帧」，绝不再是「拷贝到一半被覆写」——后者已由
            // 归还式所有权从结构上消除。
            if (FpDue(_fpRenderSeq))
                _logger?.LogInformation("[FP-RENDER] seq={Seq} {W}x{H} snap={Snap}",
                    _fpRenderSeq, sw, sh, FpBgra(snapshot, sw, sh));
            _fpRenderSeq++;

            EnsureBitmap(sw, sh, _bitmapFormat);
            if (_bitmap is not null)
            {
                long lockStart = Stopwatch.GetTimestamp();
                using (var locked = _bitmap.Lock())
                {
                    // staging 为紧凑 BGRA（stride = w*4）；位图 RowBytes 由平台/后端决定，
                    // 可能含对齐填充而**不等于** w*4。必须按行拷贝、各自按自身 stride 步进：
                    // 整块拷贝会让每行累积错位（第 n 行偏 nx(RowBytes-wx4) 字节），
                    // 表现为画面块状破碎、色块错位、拖影（此类破碎的成因）。
                    int srcStride = sw * 4;
                    int dstStride = locked.RowBytes;

                    if (!_strideDiagLogged)
                    {
                        _strideDiagLogged = true;
                        _logger?.LogInformation(
                            "[SKIA-STRIDE] staging stride={SrcStride} bitmap RowBytes={DstStride} " +
                            "尺寸={W}x{H} 行距是否一致={Same}（不一致时按行拷贝，整块拷贝会导致行错位）",
                            srcStride, dstStride, sw, sh, srcStride == dstStride);
                    }

                    if (srcStride == dstStride)
                    {
                        // 行距一致：整块拷贝（**单次** P/Invoke，最快）。
                        System.Runtime.InteropServices.Marshal.Copy(
                            snapshot, 0, locked.Address, sh * srcStride);
                    }
                    else
                    {
                        // 行距不一致（位图含对齐填充）：必须按行拷贝，否则每行累积错位 -> 画面块状破碎。
                        // 用 Span 逐行拷贝而非逐行 Marshal.Copy —— 纯托管内存复制，规避逐行 P/Invoke 开销。
                        int copyBytes = Math.Min(srcStride, dstStride);
                        unsafe
                        {
                            var dst = new Span<byte>((void*)locked.Address, sh * dstStride);
                            for (int y = 0; y < sh; y++)
                            {
                                snapshot.AsSpan(y * srcStride, copyBytes)
                                        .CopyTo(dst.Slice(y * dstStride, copyBytes));
                            }
                        }
                    }
                }

                // 位图上传耗时诊断（每 60 帧一次）：区分「转换慢」与「位图 Lock/拷贝慢」。
                _uploadSamples++;
                _uploadTicks += Stopwatch.GetElapsedTime(lockStart).Ticks;
                if (_uploadSamples >= UploadLogInterval)
                {
                    double avgMs = Stopwatch.GetElapsedTime(0, _uploadTicks).TotalMilliseconds / _uploadSamples;
                    int freeDepth;
                    int overwritten;
                    int skipped;
                    int poolSkipped;
                    lock (_gate)
                    {
                        freeDepth = _free.Count;
                        overwritten = _framesOverwritten;
                        _framesOverwritten = 0;
                        skipped = _framesSkipped;
                        _framesSkipped = 0;
                        poolSkipped = _framesPoolSkipped;
                        _framesPoolSkipped = 0;
                    }
                    _logger?.LogInformation(
                        "[SKIA-UPLOAD] 位图 Lock+拷贝性能: 样本={N} 平均={AvgMs:F2}ms/帧 尺寸={W}x{H} " +
                        "缓冲池自由={Free} 未渲染被顶掉={Ovr} 跳过转换={Skip} 池空在途跳帧={PoolSkip}（后三者>0 即渲染线程落后于管线）",
                        _uploadSamples, avgMs, sw, sh, freeDepth, overwritten, skipped, poolSkipped);
                    _uploadSamples = 0;
                    _uploadTicks = 0;
                }
            }

            // 首帧渲染输出统计：验证 YUV->BGRA 转换结果。与解码侧 Y 均值对照，
            // 中性灰/正常画面下 B/G/R 均值应彼此接近且 约等于Y；若显著偏色（R 远大于 G/B 或整体过暗/过亮）
            // 即转换缺陷在渲染侧；若 RGB 正常则问题在解码输出（需 dump 解码 YUV 对比）。
            if (!_renderDiagLogged)
            {
                _renderDiagLogged = true;
                int n = sw * sh;
                long bSum = 0, gSum = 0, rSum = 0;
                int px = 0;
                for (int i = 0; i + 3 < snapshot.Length && px < n; i += 4, px++)
                {
                    bSum += snapshot[i];
                    gSum += snapshot[i + 1];
                    rSum += snapshot[i + 2];
                }
                _logger?.LogInformation(
                    "[SKIA-RENDER-DIAG] 渲染输出 BGRA 统计 尺寸={W}x{H} | B均值={B:g} G均值={G:g} R均值={R:g}",
                    sw, sh, (double)bSum / n, (double)gSum / n, (double)rSum / n);
            }

            // 像素已全部拷进位图，snapshot 不再有读者 —— 此刻才归还自由队列。
            // 归还前 Present 只能从 _free 取缓冲，拿不到这块，因此不存在「拷贝到一半被覆写」。
            lock (_gate)
            {
                _inFlight--;
                ReturnBuffer(snapshot);
            }
        }

        if (_bitmap is not null && _bitmapW > 0 && _bitmapH > 0)
        {
            // 单位统一为 DIP（设备无关像素）：
            // - WriteableBitmap 的 DPI 已固定为 96（见 EnsureBitmap），故其逻辑尺寸 = 物理像素尺寸，
            //   即 _bitmapW/_bitmapH 可直接当作 DIP 帧尺寸参与布局计算。
            // - _targetW/_targetH 来自 OnSizeChanged 的 e.NewSize（DIP），无需再乘 scale。
            // 禁止把「物理像素帧」与「DIP target」混算、或把 bitmap DPI 设为 96*scale：
            // DrawImage 会再按 DPI 缩放一次 -> 实际绘制放大 scale 倍、只显示左上角局部（溢出）。
            var destRect = CalculateDestRect(_bitmapW, _bitmapH, _targetW, _targetH, AspectRatioMode);

            // 一次性诊断（溢出定位）：目标区/位图/目标矩形/模式/scale。destRect 必须落在
            // [0,0,_targetW,_targetH] 内（Uniform 模式数学上不溢出）。
            if (!_destRectLogged)
            {
                _destRectLogged = true;
                _logger?.LogInformation(
                    "[SKIA-PRESENT] 首帧绘制 target={TW}x{TH}(DIP) bitmap={BW}x{BH}(DIP) scale={Scale} mode={Mode} destRect={Rect} 设备缩放比={Ratio:F3} 插值={Interp}",
                    _targetW, _targetH, _bitmapW, _bitmapH, _scale, AspectRatioMode, destRect,
                    DeviceScaleRatio(destRect), ChooseInterpolation(destRect));
            }

            // 硬裁剪保险：画面绘制永远不越过控件边界（防御 destRect 异常导致的"溢出屏幕"）。
            using var clip = drawingContext.PushClip(new Rect(0, 0, _targetW, _targetH));
            // 插值模式按**设备缩放比**选择，不能一律 HighQuality：
            // HighQuality（三次插值，逐像素 16 taps）只在重度缩小时才需要（抑制摩尔纹），
            // 而在 1:1 贴块时是纯粹的浪费——位图设备像素与 destRect 设备像素相等（比值=1.0）时，
            // 每帧为全分辨率像素白付三次插值开销，可把渲染线程拖到远低于管线能力。
            using var opts = drawingContext.PushRenderOptions(new RenderOptions
            {
                BitmapInterpolationMode = ChooseInterpolation(destRect),
            });
            long drawStart = Stopwatch.GetTimestamp();
            drawingContext.DrawImage(_bitmap, destRect);
            _drawTicks += Stopwatch.GetElapsedTime(drawStart).Ticks;
        }

        // 渲染线程整帧诊断：区分「渲染线程自己慢」与「合成器调用频率低」。
        // 未渲染被顶掉的计数持续为正 则 上屏 fps 低于管线 fps，须结合本组计时定位瓶颈归属。
        _renderSamples++;
        _renderTicks += Stopwatch.GetElapsedTime(renderStart).Ticks;
        _renderGapTicks += gap;
        if (_renderSamples >= RenderLogInterval)
        {
            double selfMs = Stopwatch.GetElapsedTime(0, _renderTicks).TotalMilliseconds / _renderSamples;
            double drawMs = Stopwatch.GetElapsedTime(0, _drawTicks).TotalMilliseconds / _renderSamples;
            double gapMs = Stopwatch.GetElapsedTime(0, _renderGapTicks).TotalMilliseconds / _renderSamples;
            _logger?.LogInformation(
                "[SKIA-RENDER] 渲染线程: 样本={N} 调用间隔={Gap:F1}ms(⇒{Fps:F1}fps) Render自身={Self:F2}ms DrawImage={Draw:F2}ms",
                _renderSamples, gapMs, gapMs > 0 ? 1000.0 / gapMs : 0, selfMs, drawMs);
            _renderSamples = 0;
            _renderTicks = 0;
            _drawTicks = 0;
            _renderGapTicks = 0;
        }
    }

    // 溢出诊断一次性标志（[SKIA-PRESENT] 首帧绘制）
}
