using System;

namespace LingFan.Media.Renderers.Vulkan;

// 独立设备侧帧拷贝：目标内存不再引用解码池或外部导入句柄。
public sealed unsafe partial class VulkanGpuFrameProducer
{
    private bool TryCopyImage(VulkanImageResource source, out IFrameResource? copy)
    {
        copy = null;
        if (source.Format is not (PixelFormat.BGRA32 or PixelFormat.RGBA32) || source.Image.Handle == 0)
            return false;

        Image destination = default;
        DeviceMemory memory = default;
        VulkanImageResource? result = null;
        lock (_operationsLifetime.SyncRoot)
        lock (_queueGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            try
            {
                if (!TryCreateCopyTarget(source, out destination, out memory) ||
                    !EnsureCopyResources())
                {
                    ReleaseCopyTarget(destination, memory);
                    return false;
                }

                RecordImageCopy(source, destination);
                CommandBuffer command = _copyCommandBuffer;
                var submit = new SubmitInfo
                {
                    SType = StructureType.SubmitInfo,
                    CommandBufferCount = 1,
                    PCommandBuffers = &command,
                };
                if (VulkanNative.QueueSubmit(_graphicsQueue, 1, &submit, 0) != Result.Success ||
                    VulkanNative.QueueWaitIdle(_graphicsQueue) != Result.Success)
                {
                    ReleaseCopyTarget(destination, memory);
                    return false;
                }

                result = new VulkanImageResource(_deviceLifetime, _device, destination, memory,
                    source.Width, source.Height, source.Format, 0, ImageLayout.TransferSrcOptimal,
                    r => ReadbackRgbaToCpu(r), deviceCopy: TryCopyImage, operationsLifetime: _operationsLifetime);
                copy = result;
                return true;
            }
            catch (Exception)
            {
                if (result is null)
                    ReleaseCopyTarget(destination, memory);
                else
                    result.Dispose();
                result = null;
                copy = null;
                return false;
            }
        }
    }

    private bool TryCreateCopyTarget(VulkanImageResource source, out Image image, out DeviceMemory memory)
    {
        image = default;
        memory = default;
        // 此路径只复制生产者交付的单层 RGBA/BGRA 图像；源切片仍按导入索引读取。
        var info = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = source.Format == PixelFormat.BGRA32 ? Format.B8G8R8A8Unorm : Format.R8G8B8A8Unorm,
            Extent = new Extent3D((uint)source.Width, (uint)source.Height, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit,
            SharingMode = SharingMode.Exclusive,
            InitialLayout = ImageLayout.Undefined,
        };
        if (VulkanNative.CreateImage(_device, &info, null, out image) != Result.Success)
            return false;
        MemoryRequirements requirements;
        VulkanNative.GetImageMemoryRequirements(_device, image, &requirements);
        var allocate = new MemoryAllocateInfo
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = requirements.Size,
            MemoryTypeIndex = FindMemoryType(requirements.MemoryTypeBits),
        };
        if (VulkanNative.AllocateMemory(_device, &allocate, null, out memory) != Result.Success)
        {
            VulkanNative.DestroyImage(_device, image, null);
            image = default;
            return false;
        }
        if (VulkanNative.BindImageMemory(_device, image, memory, 0) != Result.Success)
        {
            VulkanNative.DestroyImage(_device, image, null);
            VulkanNative.FreeMemory(_device, memory, null);
            image = default;
            memory = default;
            return false;
        }
        return true;
    }

    private void RecordImageCopy(VulkanImageResource source, Image destination)
    {
        VulkanNative.ResetCommandBuffer(_copyCommandBuffer, CommandBufferResetFlags.None);
        var begin = new CommandBufferBeginInfo
        {
            SType = StructureType.CommandBufferBeginInfo,
            Flags = CommandBufferUsageFlags.OneTimeSubmitBit,
        };
        if (VulkanNative.BeginCommandBuffer(_copyCommandBuffer, ref begin) != Result.Success)
            throw new InvalidOperationException("Vulkan 设备侧拷贝无法开始记录命令。");

        var layers = new ImageSubresourceLayers
        {
            AspectMask = ImageAspectFlags.ColorBit,
            MipLevel = 0,
            BaseArrayLayer = (uint)source.SubresourceIndex,
            LayerCount = 1,
        };
        var destinationLayers = layers;
        destinationLayers.BaseArrayLayer = 0;
        var sourceBarrier = CreateImageBarrier(source.Image, source.CurrentLayout,
            ImageLayout.TransferSrcOptimal, AccessFlags.MemoryWriteBit, AccessFlags.TransferReadBit, layers);
        var destinationBarrier = CreateImageBarrier(destination, ImageLayout.Undefined,
            ImageLayout.TransferDstOptimal, AccessFlags.None, AccessFlags.TransferWriteBit, destinationLayers);
        VulkanNative.CmdPipelineBarrier(_copyCommandBuffer,
            PipelineStageFlags.AllCommandsBit, PipelineStageFlags.TransferBit,
            0, 0, null, 0, null, 1, &sourceBarrier);
        VulkanNative.CmdPipelineBarrier(_copyCommandBuffer,
            PipelineStageFlags.TopOfPipeBit, PipelineStageFlags.TransferBit,
            0, 0, null, 0, null, 1, &destinationBarrier);
        var region = new ImageCopy
        {
            SrcSubresource = layers,
            DstSubresource = destinationLayers,
            Extent = new Extent3D((uint)source.Width, (uint)source.Height, 1),
        };
        VulkanNative.CmdCopyImage(_copyCommandBuffer, source.Image, ImageLayout.TransferSrcOptimal,
            destination, ImageLayout.TransferDstOptimal, 1, &region);
        destinationBarrier = CreateImageBarrier(destination, ImageLayout.TransferDstOptimal,
            ImageLayout.TransferSrcOptimal, AccessFlags.TransferWriteBit, AccessFlags.TransferReadBit, destinationLayers);
        VulkanNative.CmdPipelineBarrier(_copyCommandBuffer,
            PipelineStageFlags.TransferBit, PipelineStageFlags.TransferBit,
            0, 0, null, 0, null, 1, &destinationBarrier);
        if (VulkanNative.EndCommandBuffer(_copyCommandBuffer) != Result.Success)
            throw new InvalidOperationException("Vulkan 设备侧拷贝无法结束记录命令。");
        source.UpdateCurrentLayout(ImageLayout.TransferSrcOptimal);
    }

    /// <summary>建立复制专用命令池与命令缓冲，避免与异步导入和回读共用录制状态。</summary>
    private bool EnsureCopyResources()
    {
        if (_copyCommandPool.Handle != 0) return true;
        var pool = new CommandPoolCreateInfo
        {
            SType = StructureType.CommandPoolCreateInfo,
            QueueFamilyIndex = _graphicsQueueFamily,
            Flags = CommandPoolCreateFlags.ResetCommandBufferBit,
        };
        if (VulkanNative.CreateCommandPool(_device, ref pool, null, out _copyCommandPool) != Result.Success)
            return false;
        var allocate = new CommandBufferAllocateInfo
        {
            SType = StructureType.CommandBufferAllocateInfo,
            CommandPool = _copyCommandPool,
            Level = CommandBufferLevel.Primary,
            CommandBufferCount = 1,
        };
        fixed (CommandBuffer* command = &_copyCommandBuffer)
            return VulkanNative.AllocateCommandBuffers(_device, &allocate, command) == Result.Success;
    }

    private static ImageMemoryBarrier CreateImageBarrier(Image image, ImageLayout oldLayout, ImageLayout newLayout,
        AccessFlags sourceAccess, AccessFlags destinationAccess, ImageSubresourceLayers layers)
        => new()
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = sourceAccess,
            DstAccessMask = destinationAccess,
            OldLayout = oldLayout,
            NewLayout = newLayout,
            SrcQueueFamilyIndex = ~0u,
            DstQueueFamilyIndex = ~0u,
            Image = image,
            SubresourceRange = new ImageSubresourceRange
            {
                AspectMask = layers.AspectMask,
                BaseMipLevel = layers.MipLevel,
                LevelCount = 1,
                BaseArrayLayer = layers.BaseArrayLayer,
                LayerCount = layers.LayerCount,
            },
        };

    private void ReleaseCopyTarget(Image image, DeviceMemory memory)
    {
        if (image.Handle != 0) VulkanNative.DestroyImage(_device, image, null);
        if (memory.Handle != 0) VulkanNative.FreeMemory(_device, memory, null);
    }
}
