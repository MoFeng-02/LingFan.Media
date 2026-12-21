using LingFan.Media.Abstractions;

namespace LingFan.Media.Backends.MediaFoundation.Tests;

/// <summary>自产 CC0 样本的顶部横条判定（NV12 软件帧）：整秒前 100ms 为黄色，其余时间为背景色。</summary>
internal static class Nv12TopBar
{
    /// <summary>取顶部横条中点像素并判断是否为黄色。</summary>
    /// <param name="frame">软件解码帧（NV12）。</param>
    /// <returns>黄色返回 true，否则 false。</returns>
    public static bool IsYellow(VideoFrame frame)
    {
        if (frame.Resource is not SoftwareFrameResource resource)
            throw new InvalidOperationException("软件解码帧应为 SoftwareFrameResource。");
        if (frame.Format != PixelFormat.NV12)
            throw new NotSupportedException($"未支持的像素格式 {frame.Format}。");

        ReadOnlySpan<byte> data = resource.Data.Span;
        int width = frame.Width;
        int height = frame.Height;
        int x = width / 2;
        int y = Math.Clamp(height / 40, 4, 16);

        int luma = data[y * width + x];
        int uvBase = width * height + (y / 2) * width + (x / 2) * 2;
        int cb = data[uvBase];
        int cr = data[uvBase + 1];
        return luma > 150 && cb < 100 && cr > 110;
    }
}
