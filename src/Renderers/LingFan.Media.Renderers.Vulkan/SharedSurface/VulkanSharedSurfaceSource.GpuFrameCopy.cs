namespace LingFan.Media.Renderers.Vulkan;

// VulkanSharedSurfaceSource 的 GPU 纹理帧拷贝职责段（部分类，由 VulkanSharedSurfaceSource.cs 按职责拆分，编译期等价）。
// 把解码侧交付的 Vulkan GPU 纹理帧（Linux VAAPI→dma_buf→Vulkan 零拷贝等）经 vkCmdCopyImage
// 拷进共享离屏表面，全程 GPU 内，无 CPU 像素拷贝；帧写入编排在 Write 主段。
internal sealed unsafe partial class VulkanSharedSurfaceSource
{
    // GPU 纹理帧路径首次启用已通告标志（一次性诊断打印，防刷屏）。
    private bool _announcedGpuFrame;

    /// <summary>记录 GPU 纹理帧到共享离屏表面的拷贝（vkCmdCopyImage）。返回是否成功记录。</summary>
    /// <remarks>
    /// 源图像由生产者交付（<see cref="VulkanImageResource.CurrentLayout"/> 为其交付布局，
    /// 转换器末态通常已是 TransferSrcOptimal）；与共享表面同格式（BGRA8）故直接拷贝，不经着色器。
    /// </remarks>
    /// <param name="frame">解码侧交付的 Vulkan GPU 纹理帧。</param>
    /// <param name="w">帧宽。</param>
    /// <param name="h">帧高。</param>
    private bool TryRecordGpuFrameCopy(VulkanImageResource frame, int w, int h)
    {
        CommandBufferBeginInfo beginInfo = new()
        {
            SType = StructureType.CommandBufferBeginInfo,
            Flags = CommandBufferUsageFlags.OneTimeSubmitBit,
        };
        if (VulkanNative.BeginCommandBuffer(_commandBuffer, ref beginInfo) != Result.Success)
        {
            _logger.LogWarning("Vulkan 共享表面 BeginCommandBuffer（GPU 纹理帧）失败。");
            return false;
        }
        try
        {
            // 解码侧交付的 Vulkan 图像原点在左下，合成器按左上采样——直拷会上下颠倒，故翻转写入。
            CopyToSharedImage(_commandBuffer, frame.Image, frame.CurrentLayout,
                AccessFlags.TransferWriteBit, PipelineStageFlags.TransferBit, w, h, flipY: true);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Vulkan 共享表面 GPU 纹理帧拷贝记录失败。");
            VulkanNative.ResetCommandBuffer(_commandBuffer, 0);
            return false;
        }
    }
}
