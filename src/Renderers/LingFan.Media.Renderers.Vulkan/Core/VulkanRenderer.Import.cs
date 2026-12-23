using LingFan.Media.GPUShare.Android;

namespace LingFan.Media.Renderers.Vulkan;

internal sealed unsafe partial class VulkanRenderer
{
    /// <summary>把 Android AHB 帧在 GPU 内导入为 Vulkan 纹理，保持原帧时间线元数据。</summary>
    private VideoFrame PrepareFrameForPresent(VideoFrame frame)
    {
        if (frame.Resource is not AndroidHardwareBufferFrameResource ahb)
            return frame;
        if (_frameProducer is null || !_frameProducer.IsImportSupported(GpuFrameImportKind.AndroidHardwareBuffer))
            throw new NotSupportedException("当前 Vulkan 设备不支持 AHB 导入，不能执行 GPU 零拷贝呈现。");
        if (!ahb.TryRetain())
            throw new ObjectDisposedException(nameof(ahb));

        var source = new GpuFrameImportSource
        {
            Kind = GpuFrameImportKind.AndroidHardwareBuffer,
            Handle = ahb.AhbHandle,
            Width = ahb.Width,
            Height = ahb.Height,
            Format = ahb.Format,
            LifetimeOwner = ahb,
        };
        if (!_frameProducer.TryImport(source, out IGpuTextureResource? texture) || texture is null)
            throw new NotSupportedException("Vulkan 未能导入 AHB，GPU 零拷贝呈现未成立。");

        _logger.LogDebug("[VULKAN-AHB] GPU 导入成功，{W}x{H}，格式 {Format}。", texture.Width, texture.Height, texture.Format);
        return new VideoFrame(texture.Width, texture.Height, texture.Format, texture,
            frame.Timestamp, frame.Duration, frame.KeyFrame, frame.ColorInfo, frame.RotationDegrees);
    }
}
