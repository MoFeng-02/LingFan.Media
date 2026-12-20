using System;

namespace LingFan.Media.Backends.MediaFoundation.Decoders;

/// <summary>
/// NV12 源布局解析与紧凑拷贝（纯函数，无 COM 依赖，可独立单测）。
/// MFT 软解输出的行跨度（stride）不一定等于编码宽：部分 MFT 按 256 字节等对齐输出，
/// 逐行拷贝必须按真实 stride 取行，否则行尾渐进错位（斜条纹/花屏）。
/// stride 优先取协商属性 MF_MT_DEFAULT_STRIDE；缺失时只接受可验证的紧凑布局，
/// 不可验证即返回 0 由调用方 fail-closed——绝不按臆断 stride 产出坏帧。
/// </summary>
internal static class MFNv12Layout
{
    /// <summary>
    /// 解析源行跨度（字节）。优先协商的 <c>MF_MT_DEFAULT_STRIDE</c>（正值且不小于编码宽）；
    /// 缺失/非法时仅当 buffer 实长恰为紧凑布局（codedW*codedH*3/2）才接受 stride=编码宽。
    /// 返回 0 表示布局不可验证，调用方必须拒绝提取该帧。
    /// </summary>
    /// <param name="attributeStride">协商属性读到的行跨度（UINT32 存 INT32；负值=bottom-up，本路径不支持）。</param>
    /// <param name="codedWidth">编码宽（宏块对齐）。</param>
    /// <param name="codedHeight">编码高（宏块对齐）。</param>
    /// <param name="bufferLength">源 buffer 实际字节长度。</param>
    internal static int ResolveStride(int attributeStride, int codedWidth, int codedHeight, long bufferLength)
    {
        if (codedWidth <= 0 || codedHeight <= 0)
            return 0;
        if (attributeStride >= codedWidth)
            return attributeStride;
        long compactLength = (long)codedWidth * codedHeight * 3 / 2;
        return bufferLength == compactLength ? codedWidth : 0;
    }

    /// <summary>
    /// 把 NV12 从源 stride 布局拷贝到紧凑显示布局（stride=显示宽），按显示孔径偏移裁剪。
    /// NV12 平面布局：Y 平面 codedHeight 行 + UV 交错平面 codedHeight/2 行，两平面行跨度相同；
    /// UV 平面起点 = stride*codedHeight（不是 codedWidth*codedHeight）。
    /// 源 buffer 不足以承载声明布局、尺寸/偏移越界或目标长度不符时返回 false（fail-closed）。
    /// </summary>
    /// <param name="source">源 buffer（含行填充）。</param>
    /// <param name="sourceStride">源行跨度（字节，须不小于编码宽）。</param>
    /// <param name="codedWidth">编码宽。</param>
    /// <param name="codedHeight">编码高。</param>
    /// <param name="displayWidth">显示宽（孔径裁剪后）。</param>
    /// <param name="displayHeight">显示高。</param>
    /// <param name="offsetX">显示孔径 X 偏移（编码帧内）。</param>
    /// <param name="offsetY">显示孔径 Y 偏移（编码帧内）。</param>
    /// <param name="destination">目标紧凑布局（长度须为 displayW*displayH*3/2）。</param>
    internal static bool TryCopyToCompact(
        ReadOnlySpan<byte> source, int sourceStride,
        int codedWidth, int codedHeight,
        int displayWidth, int displayHeight,
        int offsetX, int offsetY,
        Span<byte> destination)
    {
        if (sourceStride < codedWidth || codedWidth <= 0 || codedHeight <= 0)
            return false;
        if (displayWidth <= 0 || displayHeight <= 0 || displayWidth > codedWidth || displayHeight > codedHeight)
            return false;
        if (offsetX < 0 || offsetY < 0 || offsetX + displayWidth > codedWidth || offsetY + displayHeight > codedHeight)
            return false;
        long required = (long)sourceStride * codedHeight * 3 / 2;
        if (source.Length < required)
            return false;
        int dstLen = displayWidth * displayHeight * 3 / 2;
        if (destination.Length != dstLen)
            return false;

        // 快路径：紧凑布局且无裁剪——整块拷贝（热路径常见形态）。
        if (sourceStride == codedWidth && offsetX == 0 && offsetY == 0
            && displayWidth == codedWidth && displayHeight == codedHeight)
        {
            source[..dstLen].CopyTo(destination);
            return true;
        }

        // UV 列偏移须对齐到偶数：NV12 的 U,V 交错对一对覆盖 2 列 Y。
        int uvOffX = offsetX & ~1;
        int uvOffY = offsetY / 2;
        for (int y = 0; y < displayHeight; y++)
            source.Slice((offsetY + y) * sourceStride + offsetX, displayWidth)
                  .CopyTo(destination.Slice(y * displayWidth, displayWidth));
        int srcUv = sourceStride * codedHeight;
        int dstUv = displayWidth * displayHeight;
        for (int y = 0; y < displayHeight / 2; y++)
            source.Slice(srcUv + (uvOffY + y) * sourceStride + uvOffX, displayWidth)
                  .CopyTo(destination.Slice(dstUv + y * displayWidth, displayWidth));
        return true;
    }
}
