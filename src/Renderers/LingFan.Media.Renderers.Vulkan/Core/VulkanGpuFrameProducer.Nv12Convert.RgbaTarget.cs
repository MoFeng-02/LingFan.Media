using System;
using System.Runtime.InteropServices;

namespace LingFan.Media.Renderers.Vulkan;

// VulkanGpuFrameProducer 的 RGBA 目标段（TryCreateRgbaTarget/ReleaseRgbaTarget/EnsureConvertResources/TryConvertNv12），部分类，由 VulkanGpuFrameProducer.Nv12Convert.cs 按职责拆分，编译期等价。
public sealed unsafe partial class VulkanGpuFrameProducer
{
    /// <summary>建 RGBA 目标 VkImage（ColorAttachmentBit | TransferSrcBit）+ 设备内存 + 视图；失败清理并返回 false。</summary>
    private unsafe bool TryCreateRgbaTarget(uint width, uint height, Format format, out Image image, out DeviceMemory memory, out ImageView view)
    {
        image = default; memory = default; view = default;

        ImageCreateInfo imageInfo = new()
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = format,
            Extent = new Extent3D(width, height, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransferSrcBit,
            SharingMode = SharingMode.Exclusive,
            InitialLayout = ImageLayout.Undefined,
        };
        if (VulkanNative.CreateImage(_device, &imageInfo, null, out image) != Result.Success)
            return false;

        MemoryRequirements memReq;
        VulkanNative.GetImageMemoryRequirements(_device, image, &memReq);
        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReq.Size,
            MemoryTypeIndex = FindMemoryType(memReq.MemoryTypeBits),
        };
        if (VulkanNative.AllocateMemory(_device, &allocInfo, null, out memory) != Result.Success)
        {
            VulkanNative.DestroyImage(_device, image, null);
            image = default;
            return false;
        }
        if (VulkanNative.BindImageMemory(_device, image, memory, 0) != Result.Success)
        {
            VulkanNative.FreeMemory(_device, memory, null);
            VulkanNative.DestroyImage(_device, image, null);
            image = default; memory = default;
            return false;
        }

        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = image,
            ViewType = ImageViewType.Type2D,
            Format = format,
            SubresourceRange = new ImageSubresourceRange
            {
                AspectMask = ImageAspectFlags.ColorBit,
                BaseMipLevel = 0,
                LevelCount = 1,
                BaseArrayLayer = 0,
                LayerCount = 1,
            },
        };
        if (VulkanNative.CreateImageView(_device, &viewInfo, null, out view) != Result.Success)
        {
            VulkanNative.DestroyImage(_device, image, null);
            VulkanNative.FreeMemory(_device, memory, null);
            image = default; memory = default; view = default;
            return false;
        }
        return true;
    }

    /// <summary>销毁 RGBA 目标（视图 + 图像 + 内存）。</summary>
    private unsafe void ReleaseRgbaTarget(Image image, DeviceMemory memory, ImageView view)
    {
        if (view.Handle != 0) VulkanNative.DestroyImageView(_device, view, null);
        if (image.Handle != 0) VulkanNative.DestroyImage(_device, image, null);
        if (memory.Handle != 0) VulkanNative.FreeMemory(_device, memory, null);
    }

    /// <summary>惰性创建 NV12 转码资源：中性转换器 + 图形队列命令池/命令缓冲（单次）。失败返回 false。</summary>
    private unsafe bool EnsureConvertResources()
    {
        if (_converter is null)
            _converter = new VulkanNv12ToRgbaConverter(_device, _physicalDevice, _logger);

        if (_commandPool.Handle != 0)
            return true;

        uint gq = _graphicsQueueFamily;

        var poolInfo = new CommandPoolCreateInfo
        {
            SType = StructureType.CommandPoolCreateInfo,
            QueueFamilyIndex = gq,
            Flags = CommandPoolCreateFlags.ResetCommandBufferBit,
        };
        if (VulkanNative.CreateCommandPool(_device, ref poolInfo, null, out _commandPool) != Result.Success)
            return false;

        var allocInfo = new CommandBufferAllocateInfo
        {
            SType = StructureType.CommandBufferAllocateInfo,
            CommandPool = _commandPool,
            Level = CommandBufferLevel.Primary,
            CommandBufferCount = 3,
        };
        var commands = stackalloc CommandBuffer[3];
        if (VulkanNative.AllocateCommandBuffers(_device, ref allocInfo, commands) != Result.Success)
        {
            VulkanNative.DestroyCommandPool(_device, _commandPool, null);
            _commandPool = default;
            return false;
        }
        for (int i = 0; i < 3; i++) _convertCommands[i].Command = commands[i];
        return true;
    }

    /// <summary>
    /// 在独立命令缓冲内记录并提交双平面 YUV->RGBA 转换，不等待全图形队列。平面视图须于提交完成后经
    /// <see cref="VulkanNv12ToRgbaConverter.DestroyPlaneViews"/> 销毁。
    /// </summary>
    /// <param name="nv12Image">导入的双平面源图像（8-bit NV12 或 10-bit P010）。</param>
    /// <param name="planeViews">输出：按位深创建的 Y/UV 平面视图。</param>
    /// <param name="rgbaImage">RGBA 目标图像。</param>
    /// <param name="rgbaView">RGBA 目标视图。</param>
    /// <param name="width">宽度（像素）。</param>
    /// <param name="height">高度（像素）。</param>
    /// <param name="targetFormat">RGBA 目标格式。</param>
    /// <param name="tenBit">源为 10-bit（P010）时为 <see langword="true"/>，平面视图取 R16/R16G16。</param>
    /// <param name="completionFence">输出：本次提交的独立围栏。</param>
    /// <param name="submittedCommand">输出：本次提交的命令缓冲。</param>
    /// <param name="framebuffer">输出：本槽 framebuffer。</param>
    /// <param name="importSlot">输出：已选择、可用于登记清理责任的槽。</param>
    private unsafe bool TryConvertNv12(Image nv12Image, ref (ImageView Y, ImageView UV) planeViews, Image rgbaImage, ImageView rgbaView, uint width, uint height, Format targetFormat, bool tenBit,
        out Fence completionFence, out CommandBuffer submittedCommand, out Framebuffer framebuffer,
        out ImportCommandSlot importSlot)
    {
        completionFence = default;
        submittedCommand = default;
        framebuffer = default;
        importSlot = null!;
        planeViews = _converter!.CreatePlaneViews(nv12Image, tenBit);
        _convertCommandIndex = (_convertCommandIndex + 1) % _convertCommands.Length;
        ImportCommandSlot slot = _convertCommands[_convertCommandIndex];
        if (!ReclaimImportSlot(slot, block: true)) return false;
        CommandBuffer command = slot.Command;
        if (slot.Fence.Handle == 0)
        {
            FenceCreateInfo fenceInfo = new() { SType = StructureType.FenceCreateInfo };
            if (VulkanNative.CreateFence(_device, &fenceInfo, null, out slot.Fence) != Result.Success)
                return false;
        }
        Fence fenceToReset = slot.Fence;
        VulkanNative.ResetFences(_device, 1, &fenceToReset);
        VulkanNative.ResetCommandBuffer(command, CommandBufferResetFlags.None);
        var beginInfo = new CommandBufferBeginInfo
        {
            SType = StructureType.CommandBufferBeginInfo,
            Flags = CommandBufferUsageFlags.OneTimeSubmitBit,
        };
        if (VulkanNative.BeginCommandBuffer(command, ref beginInfo) != Result.Success)
            return false;

        try
        {
            framebuffer = _converter.Convert(command, nv12Image, planeViews, ImageLayout.Undefined,
                width, height, targetFormat, rgbaImage, rgbaView, _drainImports);
        }
        catch
        {
            // 把命令缓冲移出 recording 状态（参考渲染器异常恢复手法），避免 ResetCommandBuffer 返回 VK_NOT_READY
            VulkanNative.EndCommandBuffer(command);
            return false;
        }

        if (VulkanNative.EndCommandBuffer(command) != Result.Success)
            return false;

        var submitInfo = new SubmitInfo
        {
            SType = StructureType.SubmitInfo,
            CommandBufferCount = 1,
        };
        submitInfo.PCommandBuffers = &command;
        importSlot = slot;
        if (_queueSubmit(_graphicsQueue, 1, &submitInfo, (nint)slot.Fence.Handle) != Result.Success)
        {
            AbortImportSlot(slot);
            return false;
        }
        completionFence = slot.Fence;
        submittedCommand = command;
        return true;
    }
}
