using System.Runtime.InteropServices;
using System.Text;
using LingFan.Media.GPUShare.Vulkan;
using Silk.NET.Vulkan;

namespace LingFan.Media.OpenHarmonyDecodeProbe;

/// <summary>
/// OpenHarmony Vulkan 表面探针的呈现阶段：录制清屏命令并提交到交换链，等待设备空闲。
/// </summary>
public static unsafe partial class ProbeVulkanSurface
{
    private static Result ClearAndPresent(Device device, Queue queue, uint qFamily, SwapchainKHR swapchain,
        Image[] images, StringBuilder sb)
    {
        var poolInfo = new CommandPoolCreateInfo
        {
            SType = StructureType.CommandPoolCreateInfo,
            QueueFamilyIndex = qFamily,
            Flags = CommandPoolCreateFlags.ResetCommandBufferBit,
        };
        Result r = VulkanNative.CreateCommandPool(device, ref poolInfo, null, out CommandPool pool);
        var allocInfo = new CommandBufferAllocateInfo
        {
            SType = StructureType.CommandBufferAllocateInfo,
            CommandPool = pool,
            Level = CommandBufferLevel.Primary,
            CommandBufferCount = 1,
        };
        CommandBuffer cb = default;
        VulkanNative.AllocateCommandBuffers(device, ref allocInfo, &cb);
        var begin = new CommandBufferBeginInfo
        {
            SType = StructureType.CommandBufferBeginInfo,
            Flags = CommandBufferUsageFlags.OneTimeSubmitBit,
        };
        VulkanNative.BeginCommandBuffer(cb, ref begin);

        uint imageIndex = 0;
        r = VulkanNative.AcquireNextImageKHR(device, swapchain, ulong.MaxValue, default, default, new Span<uint>(&imageIndex, 1));
        sb.AppendLine($"vkAcquireNextImageKHR: {r} index={imageIndex}");

        ClearColorValue clearColor = new() { Float32_0 = 0.0f, Float32_1 = 1.0f, Float32_2 = 0.0f, Float32_3 = 1.0f };
        ImageSubresourceRange range = new()
        {
            AspectMask = ImageAspectFlags.ColorBit,
            BaseMipLevel = 0,
            LevelCount = 1,
            BaseArrayLayer = 0,
            LayerCount = 1,
        };
        VulkanNative.CmdClearColorImage(cb, images[imageIndex], ImageLayout.TransferDstOptimal, &clearColor, 1, &range);
        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = AccessFlags.TransferWriteBit,
            DstAccessMask = AccessFlags.MemoryReadBit,
            OldLayout = ImageLayout.TransferDstOptimal,
            NewLayout = ImageLayout.PresentSrcKhr,
            SrcQueueFamilyIndex = ~0u,
            DstQueueFamilyIndex = ~0u,
            Image = images[imageIndex],
            SubresourceRange = range,
        };
        VulkanNative.CmdPipelineBarrier(cb, PipelineStageFlags.TransferBit, PipelineStageFlags.BottomOfPipeBit,
            0, 0, null, 0, null, 1, &barrier);
        VulkanNative.EndCommandBuffer(cb);

        var submit = new SubmitInfo
        {
            SType = StructureType.SubmitInfo,
            CommandBufferCount = 1,
            PCommandBuffers = &cb,
        };
        r = VulkanNative.QueueSubmit(queue, 1, &submit, default);
        sb.AppendLine($"vkQueueSubmit: {r}");
        r = VulkanNative.QueueWaitIdle(queue);
        sb.AppendLine($"vkQueueWaitIdle: {r}");
        var present = new PresentInfoKHR
        {
            SType = StructureType.PresentInfoKhr,
            SwapchainCount = 1,
            PSwapchains = &swapchain,
            PImageIndices = &imageIndex,
        };
        r = VulkanNative.QueuePresentKHR(queue, new Span<PresentInfoKHR>(&present, 1));
        sb.AppendLine($"vkQueuePresentKHR: {r}");
        VulkanNative.QueueWaitIdle(queue);

        VulkanNative.DestroyCommandPool(device, pool, null);
        return r;
    }
}
