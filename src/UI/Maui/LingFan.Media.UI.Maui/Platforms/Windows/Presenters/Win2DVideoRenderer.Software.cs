using LingFan.Media.Abstractions;

namespace LingFan.Media.UI.Maui.Platforms.Windows.Presenters;

// Win2DVideoRenderer 的软件帧段：CPU 转换 + 池化缓冲入队。
// 骨架与绘制在 Win2DVideoRenderer.cs，硬解帧在 Win2DVideoRenderer.Gpu.cs。
public sealed partial class Win2DVideoRenderer
{
    /// <summary>
    /// 软件帧转换：把 <see cref="SoftwareFrameResource"/> 的像素转成紧凑 BGRA32。
    /// </summary>
    /// <param name="software">软件帧资源。</param>
    /// <param name="videoFrame">外层视频帧（提供尺寸与旋转）。</param>
    /// <returns>待绘制帧；格式不支持时返回 null。</returns>
    /// <remarks>
    /// <para><b>为什么在管线线程做</b>：这是纯 CPU 计算，与 UI 线程无关，
    /// 放在这里可以避免绘制回调里出现毫秒级阻塞（那会直接掉帧）。</para>
    /// <para><b>旋转</b>：不在 CPU 侧旋转像素（那是整帧内存搬运），
    /// 而是把角度带进 <see cref="PendingFrame"/>，由绘制时用 canvas 变换完成——
    /// 旋转是 GPU 的零成本操作。</para>
    /// </remarks>
    private PendingFrame? ConvertSoftwareFrame(SoftwareFrameResource software, VideoFrame videoFrame)
    {
        int width = videoFrame.Width;
        int height = videoFrame.Height;
        if (width <= 0 || height <= 0)
        {
            _logger?.LogWarning("软件帧尺寸无效（{W}x{H}），本帧跳过。", width, height);
            return null;
        }

        byte[]? buffer = BgraCpuConverter.Convert(software, width, height, software.ColorInfo ?? videoFrame.ColorInfo);
        if (buffer is null)
        {
            _logger?.LogWarning("软件帧像素格式不受支持：{Format}（本帧跳过）。", software.Format);
            return null;
        }

        return PendingFrame.FromBuffer(buffer, width, height, videoFrame.RotationDegrees);
    }
}
