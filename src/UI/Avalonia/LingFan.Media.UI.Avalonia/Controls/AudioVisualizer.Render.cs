using System;
using System.Buffers;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using LingFan.Media.Abstractions;

namespace LingFan.Media.UI.Avalonia;

// AudioVisualizer 的 柱状/波形/频谱绘制段（部分类，由 AudioVisualizer.cs 按职责拆分，编译期等价）。
public sealed partial class AudioVisualizer
{
    private void RenderBars(DrawingContext drawingContext)
    {
        var barCount = Math.Max(1, BarCount);
        var width = Bounds.Width;
        var height = Bounds.Height;
        var barWidth = width / barCount;
        var gap = barWidth * 0.2;
        var actualBarWidth = barWidth - gap;

        var primaryBrush = new SolidColorBrush(PrimaryColor);
        var secondaryBrush = new SolidColorBrush(SecondaryColor);

        float[] data;
        lock (_audioDataLock) data = _audioData;

        for (var i = 0; i < barCount; i++)
        {
            // 优先使用真实数据，无订阅时回退模拟
            var value = data.Length > 0 && i < data.Length
                ? Math.Abs(data[i])
                : (float)(_random.NextDouble() * 0.8 + 0.1);

            value = Math.Clamp(value, 0f, 1f);
            var barHeight = value * height;
            var x = i * barWidth + gap / 2;
            var y = height - barHeight;

            var rect = new Rect(x, y, actualBarWidth, barHeight);
            drawingContext.DrawRectangle(secondaryBrush, null, rect);

            if (barHeight > 4)
            {
                var topRect = new Rect(x, y, actualBarWidth, 3);
                drawingContext.DrawRectangle(primaryBrush, null, topRect);
            }
        }
    }

    private void RenderWaveform(DrawingContext drawingContext)
    {
        var width = Bounds.Width;
        var height = Bounds.Height;
        var midY = height / 2;
        var primaryPen = new Pen(new SolidColorBrush(PrimaryColor), 1.5);

        float[] data;
        lock (_audioDataLock) data = _audioData;

        // 真实数据优先，无订阅时回退模拟
        var renderData = data.Length > 0 ? data : GenerateSimulatedWaveform(BarCount * 4);

        if (renderData.Length < 2)
            return;

        var stepX = width / (renderData.Length - 1);
        var geometry = new StreamGeometry();

        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(0, midY - renderData[0] * midY));
            for (var i = 1; i < renderData.Length; i++)
            {
                var x = i * stepX;
                var y = midY - renderData[i] * midY;
                ctx.LineTo(new Point(x, y));
            }
        }

        drawingContext.DrawGeometry(null, primaryPen, geometry);
    }

    private void RenderSpectrum(DrawingContext drawingContext)
    {
        float[] data;
        lock (_audioDataLock) data = _audioData;

        // 无真实数据时回退到 Bars（模拟数据），保持视觉连续性
        if (data.Length == 0)
        {
            RenderBars(drawingContext);
            return;
        }

        // FFT 频谱分析
        var n = FftProcessor.NextPow2(data.Length);
        if (n > 4096) n = 4096; // FFT 规模上限，防止极端长帧拖慢渲染

        var real = ArrayPool<float>.Shared.Rent(n);
        var imag = ArrayPool<float>.Shared.Rent(n);
        try
        {
            real.AsSpan(0, n).Clear();
            imag.AsSpan(0, n).Clear();

            var take = Math.Min(data.Length, n);
            data.AsSpan(0, take).CopyTo(real.AsSpan(0, take));

            FftProcessor.Forward(real.AsSpan(0, n), imag.AsSpan(0, n));

            // 幅度谱（去除 DC 分量，bin 区间 [1, n/2)）
            var bins = n >> 1;
            Span<float> mags = stackalloc float[bins];
            var maxMag = 1e-6f;
            for (var i = 1; i < bins; i++)
            {
                var m = MathF.Sqrt(real[i] * real[i] + imag[i] * imag[i]);
                mags[i] = m;
                if (m > maxMag) maxMag = m;
            }

            var barCount = Math.Max(1, BarCount);
            var width = Bounds.Width;
            var height = Bounds.Height;
            var barWidth = width / barCount;
            var gap = barWidth * 0.2;
            var actualBarWidth = barWidth - gap;
            var brush = new SolidColorBrush(PrimaryColor);

            for (var b = 0; b < barCount; b++)
            {
                // 该柱对应频段的 bin 平均
                var lo = 1 + (b * (bins - 1)) / barCount;
                var hi = 1 + ((b + 1) * (bins - 1)) / barCount;
                var sum = 0f;
                var cnt = 0;
                for (var i = lo; i < hi && i < bins; i++)
                {
                    sum += mags[i];
                    cnt++;
                }
                var mag = cnt > 0 ? sum / cnt : 0f;
                var norm = Math.Clamp(mag / maxMag, 0f, 1f);
                var barHeight = norm * height;
                var x = b * barWidth + gap / 2;
                var y = height - barHeight;
                drawingContext.DrawRectangle(brush, null, new Rect(x, y, actualBarWidth, barHeight));
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(real);
            ArrayPool<float>.Shared.Return(imag);
        }
    }
}
