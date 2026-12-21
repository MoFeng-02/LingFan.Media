using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.UI.Avalonia;

// 位图与生命周期职责段（部分类，按职责拆分，编译期等价）：EnsureBitmap、YUV LUT 常量、Clear/Resize/Dispose。
public sealed partial class SkiaVideoPresenter
{
    // 溢出诊断一次性标志（[SKIA-PRESENT] 首帧绘制）
    private bool _destRectLogged;
    // 行距诊断一次性标志（[SKIA-STRIDE] staging stride vs bitmap RowBytes）
    private bool _strideDiagLogged;

    /// <summary>
    /// 确保 WriteableBitmap 存在且尺寸/格式匹配（不匹配则重建）。始终在渲染线程调用。
    /// </summary>
    /// <remarks>
    /// <b>DPI 固定 96（=1.0 逻辑缩放）</b>：Avalonia 的 <see cref="WriteableBitmap"/> 逻辑尺寸 =
    /// <c>PixelSize / Dpi * 96</c>；DPI 设为 96 时逻辑尺寸 == 物理像素尺寸，与
    /// <see cref="CalculateDestRect"/> 传入的 DIP 帧/目标尺寸单位完全一致，<c>DrawImage</c>
    /// 不会再二次缩放。禁止把 DPI 设为 <c>96 * _scale</c>：那会使 bitmap 逻辑尺寸缩小为 1/scale，与 DIP 目标
    /// 混算后被 DrawImage 再放大 scale 倍，画面只显示左上角局部（溢出观感）。
    /// </remarks>
    private void EnsureBitmap(int width, int height, global::Avalonia.Platform.PixelFormat format)
    {
        if (_bitmap is null || _bitmapW != width || _bitmapH != height || _bitmapFormat != format)
        {
            _bitmap?.Dispose();
            _bitmapW = width;
            _bitmapH = height;
            _bitmapFormat = format;
            _bitmap = new WriteableBitmap(
                new PixelSize(width, height),
                new Vector(96.0, 96.0),
                format);
        }
    }

    // YUV -> BGRA 转换（BT.601 全范围 JFIF 矩阵，预计算 LUT）

    private static readonly short[] Rv = BuildYuvLut(d => (float)Bt601FullRange.Rv * d);
    private static readonly short[] Gu = BuildYuvLut(d => (float)-Bt601FullRange.Gu * d);
    private static readonly short[] Gv = BuildYuvLut(d => (float)-Bt601FullRange.Gv * d);
    private static readonly short[] Bu = BuildYuvLut(d => (float)Bt601FullRange.Bu * d);

    /// <inheritdoc/>
    public void Clear()
    {
        lock (_gate)
        {
            _bitmap?.Dispose();
            _bitmap = null;
        }
    }

    /// <inheritdoc/>
    public void Resize(int width, int height, float scale)
    {
        _targetW = width;
        _targetH = height;
        _scale = scale;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        lock (_gate)
        {
            _bitmap?.Dispose();
            _bitmap = null;
            _free.Clear();
            _pending = null;
        }
    }
}
