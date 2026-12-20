using LingFan.Media.Abstractions;

namespace LingFan.Media.Backends.FFmpeg.Integration.Tests;

/// <summary>自产 CC0 样本的顶部横条判定：整秒前 100ms 为黄色，其余时间为背景色。</summary>
internal static class VideoTopBar
{
    /// <summary>取顶部横条中点像素并判断是否为黄色。</summary>
    /// <param name="frame">软件解码帧（YUV420P 或 BGRA32）。</param>
    /// <returns>黄色返回 true，否则 false。</returns>
    public static bool IsYellow(VideoFrame frame)
    {
        if (frame.Resource is not SoftwareFrameResource resource)
            throw new InvalidOperationException("软件解码帧应为 SoftwareFrameResource。");

        int x = frame.Width / 2;
        int y = Math.Clamp(frame.Height / 40, 4, 16);
        ReadOnlySpan<byte> data = resource.Data.Span;

        if (frame.Format == PixelFormat.YUV420P)
        {
            int yIndex = y * frame.Width + x;
            int uIndex = frame.Width * frame.Height + (y / 2) * (frame.Width / 2) + x / 2;
            int vIndex = uIndex + (frame.Width / 2) * (frame.Height / 2);
            int luma = data[yIndex];
            int cb = data[uIndex];
            int cr = data[vIndex];
            return luma > 150 && cb < 100 && cr > 110;
        }

        if (frame.Format == PixelFormat.BGRA32)
        {
            int offset = (y * frame.Width + x) * 4;
            int blue = data[offset];
            int green = data[offset + 1];
            int red = data[offset + 2];
            return red > 180 && green > 180 && blue < 100;
        }

        throw new NotSupportedException($"未支持的像素格式 {frame.Format}。");
    }
}
