namespace LingFan.Media.Renderers.Shared.Viewport;

/// <summary>
/// 宽高比视口数学：按 <see cref="AspectRatioMode"/> 由源尺寸与目标尺寸计算目标视口矩形（top-left 原点）。
/// 各渲染器共用的单一真源，纯计算、不依赖任何 GPU/平台 API。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><see cref="AspectRatioMode.Fill"/>：拉伸填满整目标（不保比例）。</item>
/// <item><see cref="AspectRatioMode.Uniform"/>：保持比例、居中、留黑边（目标内的子矩形）。</item>
/// <item><see cref="AspectRatioMode.UniformToFill"/>：保持比例、居中、溢出裁剪（大于目标的矩形，仅中心可见）。</item>
/// </list>
/// <para>源宽或高非正时退回整目标（不做缩放），避免除零与负尺寸。</para>
/// </remarks>
public static class AspectRatioViewport
{
    /// <summary>计算目标视口矩形。输出 <paramref name="x"/>/<paramref name="y"/> 为矩形左上角，
    /// <paramref name="w"/>/<paramref name="h"/> 为矩形宽高；UniformToFill 时左上角可为负（溢出裁中心）。</summary>
    public static void ComputeDestRect(
        int srcW, int srcH, int dstW, int dstH, AspectRatioMode mode,
        out int x, out int y, out int w, out int h)
    {
        x = 0; y = 0; w = dstW; h = dstH;
        if (srcW <= 0 || srcH <= 0) return;

        switch (mode)
        {
            case AspectRatioMode.Uniform:
            {
                double fit = Math.Min((double)dstW / srcW, (double)dstH / srcH);
                w = Math.Max(1, (int)(srcW * fit + 0.5));
                h = Math.Max(1, (int)(srcH * fit + 0.5));
                x = (dstW - w) / 2;
                y = (dstH - h) / 2;
                break;
            }
            case AspectRatioMode.UniformToFill:
            {
                double cover = Math.Max((double)dstW / srcW, (double)dstH / srcH);
                w = Math.Max(1, (int)(srcW * cover + 0.5));
                h = Math.Max(1, (int)(srcH * cover + 0.5));
                x = (dstW - w) / 2;
                y = (dstH - h) / 2;
                break;
            }
            case AspectRatioMode.Fill:
            default:
                break;
        }
    }
}