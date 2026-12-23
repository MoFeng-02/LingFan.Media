namespace LingFan.Media.Renderers.Vulkan;

public sealed unsafe partial class VulkanGpuFrameProducer
{
    /// <summary>提交普通 RGBA 的布局准备，使用转换槽独立 fence 追踪在途工作。</summary>
    private bool PrepareImportedRgbaLayout(Image image)
    {
        if (!EnsureConvertResources()) return false;
        _convertCommandIndex = (_convertCommandIndex + 1) % _convertCommands.Length;
        ImportCommandSlot slot = _convertCommands[_convertCommandIndex];
        if (!ReclaimImportSlot(slot, block: true)) return false;
        if (slot.Fence.Handle == 0)
        {
            FenceCreateInfo fenceInfo = new() { SType = StructureType.FenceCreateInfo };
            if (VulkanNative.CreateFence(_device, &fenceInfo, null, out slot.Fence) != Result.Success)
                return false;
        }

        CommandBuffer command = slot.Command;
        Fence fence = slot.Fence;
        VulkanNative.ResetFences(_device, 1, &fence);
        VulkanNative.ResetCommandBuffer(command, CommandBufferResetFlags.None);
        var begin = new CommandBufferBeginInfo
        {
            SType = StructureType.CommandBufferBeginInfo,
            Flags = CommandBufferUsageFlags.OneTimeSubmitBit,
        };
        if (VulkanNative.BeginCommandBuffer(command, ref begin) != Result.Success) return false;
        var barrier = new ImageMemoryBarrier
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = AccessFlags.MemoryWriteBit,
            DstAccessMask = AccessFlags.TransferReadBit,
            OldLayout = ImageLayout.General,
            NewLayout = ImageLayout.TransferSrcOptimal,
            SrcQueueFamilyIndex = ~0u,
            DstQueueFamilyIndex = ~0u,
            Image = image,
            SubresourceRange = new ImageSubresourceRange
            {
                AspectMask = ImageAspectFlags.ColorBit,
                LevelCount = 1,
                LayerCount = 1,
            },
        };
        VulkanNative.CmdPipelineBarrier(command, PipelineStageFlags.AllCommandsBit,
            PipelineStageFlags.TransferBit, 0, 0, null, 0, null, 1, &barrier);
        if (VulkanNative.EndCommandBuffer(command) != Result.Success) return false;

        var submit = new SubmitInfo
        {
            SType = StructureType.SubmitInfo,
            CommandBufferCount = 1,
            PCommandBuffers = &command,
        };
        lock (_queueGate)
        {
            if (_queueSubmit(_graphicsQueue, 1, &submit, (nint)fence.Handle) != Result.Success)
                return false;
            RegisterImportSlot(fence, command, static () => { }, static () => { });
            return true;
        }
    }
}
