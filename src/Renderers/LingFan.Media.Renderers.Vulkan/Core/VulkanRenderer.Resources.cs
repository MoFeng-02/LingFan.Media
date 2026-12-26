using System.Diagnostics;
using LingFan.Media.GPUShare.Vulkan;

namespace LingFan.Media.Renderers.Vulkan;

// VulkanRenderer 的 Resources 职责段（部分类，由 VulkanRenderer.cs 按职责拆分，编译期等价）。
// 字段与核心编排（ctor/Attach/Present/Clear/Detach/Dispose）在主文件；全部同步原生调用，_gate 串行化。
internal sealed unsafe partial class VulkanRenderer
{
    internal void CreateCommandPoolAndBuffer()
    {
        CommandPoolCreateInfo poolInfo = new()
        {
            SType = StructureType.CommandPoolCreateInfo,
            Flags = CommandPoolCreateFlags.ResetCommandBufferBit,
            QueueFamilyIndex = _queueFamilyIndex,
        };

        Result result = VulkanNative.CreateCommandPool(_device, ref poolInfo, null, out _commandPool);
        if (result != Result.Success)
            throw new InvalidOperationException($"vkCreateCommandPool 失败: {result}");

        CommandBufferAllocateInfo allocInfo = new()
        {
            SType = StructureType.CommandBufferAllocateInfo,
            CommandPool = _commandPool,
            Level = CommandBufferLevel.Primary,
            CommandBufferCount = 1,
        };

        allocInfo.CommandBufferCount = (uint)FrameRingSize;
        _frameCommandBuffers = new CommandBuffer[FrameRingSize];
        fixed (CommandBuffer* pCmds = _frameCommandBuffers)
        {
            // 检查 AllocateCommandBuffers 返回值
            result = VulkanNative.AllocateCommandBuffers(_device, &allocInfo, pCmds);
            if (result != Result.Success)
                throw new InvalidOperationException($"vkAllocateCommandBuffers 失败: {result}");
        }
        _commandBuffer = _frameCommandBuffers[0];

        // 每槽一个围栏（初始 unsignaled）：QueueSubmit 携带，复用槽前等待
        FenceCreateInfo fenceInfo = new() { SType = StructureType.FenceCreateInfo };
        _frameFences = new Fence[FrameRingSize];
        for (int i = 0; i < FrameRingSize; i++)
        {
            Result fr = VulkanNative.CreateFence(_device, &fenceInfo, null, out _frameFences[i]);
            if (fr != Result.Success)
                throw new InvalidOperationException($"vkCreateFence（frame[{i}]）失败: {fr}");
        }
        _frameInFlight = new bool[FrameRingSize];
        _frameIndex = 0;
    }

    /// <summary>
    /// 取下一帧环槽：等同槽上一帧围栏（有限超时，超时按设备丢失处理）、复位围栏与命令缓冲，
    /// 并把 imageAvailable 切到本槽信号量。调用方须持有 <c>_gate</c> 锁。
    /// 等待时间计入 <c>_profGpuTicks</c>（即「等上一同槽帧」而非每帧全队列空闲）。
    /// </summary>
    private void BeginFrameRing()
    {
        _frameIndex = (_frameIndex + 1) % FrameRingSize;
        if (_frameInFlight[_frameIndex])
        {
            long tWait = Stopwatch.GetTimestamp();
            Fence fence = _frameFences[_frameIndex];
            Result wr = VulkanNative.WaitForFences(_device, 1, &fence, 1, FrameFenceTimeoutNs);
            ThrowIfDeviceLost(wr, "vkWaitForFences/帧环");
            if (wr != Result.Success)
                throw new InvalidOperationException($"等待帧环围栏失败（GPU 超时或异常）: {wr}");
            _profGpuTicks += Stopwatch.GetTimestamp() - tWait;
            _frameInFlight[_frameIndex] = false;
        }
        // 本槽上一提交的 GPU 工作已完成（或本槽无在途提交）：释放其保活的源图像引用，
        // 引用归零才真正销毁源 VkImage/解钉源缓冲。
        ReleaseSlotSource(_frameIndex);
        Fence rf = _frameFences[_frameIndex];
        VulkanNative.ResetFences(_device, 1, &rf);
        CommandBuffer cb = _frameCommandBuffers[_frameIndex];
        Result rr = VulkanNative.ResetCommandBuffer(cb, CommandBufferResetFlags.None);
        if (rr != Result.Success)
            throw new InvalidOperationException($"vkResetCommandBuffer 失败: {rr}");
        _commandBuffer = cb;
    }

    private void CreateSemaphores()
    {
        SemaphoreCreateInfo semInfo = new() { SType = StructureType.SemaphoreCreateInfo };

        _frameImageAvailable = new Semaphore[FrameRingSize];
        for (int i = 0; i < FrameRingSize; i++)
        {
            Result r1 = VulkanNative.CreateSemaphore(_device, ref semInfo, null, out _frameImageAvailable[i]);
            if (r1 != Result.Success)
                throw new InvalidOperationException($"vkCreateSemaphore（imageAvailable[{i}]）失败: {r1}");
        }

        // renderFinished 按 SwapChain 图像数建独立信号量数组，索引 = imageIndex。
        int n = _swapchainImages.Length;
        _renderFinishedSemaphores = new Semaphore[n];
        for (int i = 0; i < n; i++)
        {
            Result r = VulkanNative.CreateSemaphore(_device, ref semInfo, null, out _renderFinishedSemaphores[i]);
            if (r != Result.Success)
                throw new InvalidOperationException($"vkCreateSemaphore（renderFinished[{i}]）失败: {r}");
        }
    }

    private void CreateShaderPipeline()
    {
        _shaderPipeline = new VulkanShaderPipeline(_physicalDevice, _device);
        _shaderPipeline.EnsureSwapchainResources(_swapchainFormat, _swapchainExtent, _swapchainImages);
    }

    private void EnsureStagingBuffer(ulong requiredSize)
    {
        if (StagingBuffer.Handle != 0 && StagingBufferSize >= requiredSize) return;

        if (StagingBuffer.Handle != 0)
        {
            // realloc：先解持久映射再释放，避免悬空映射
            if (StagingMapped != null)
            {
                VulkanNative.UnmapMemory(_device, StagingMemory);
                StagingMapped = null;
            }
            VulkanNative.DestroyBuffer(_device, StagingBuffer, null);
            VulkanNative.FreeMemory(_device, StagingMemory, null);
            // 重置为 default 防止双重释放——若后续 CreateBuffer/AllocateMemory 失败，
            // ReleaseSessionResources 会通过陈旧句柄再次释放已释放的内存
            StagingBuffer = default;
            StagingMemory = default;
        }

        BufferCreateInfo bufInfo = new()
        {
            SType = StructureType.BufferCreateInfo,
            Size = requiredSize,
            Usage = BufferUsageFlags.TransferSrcBit,
            SharingMode = SharingMode.Exclusive,
        };

        Result result = VulkanNative.CreateBuffer(_device, ref bufInfo, null, out StagingBuffer);
        if (result != Result.Success)
            throw new InvalidOperationException($"vkCreateBuffer 失败: {result}");

        MemoryRequirements memReq;
        VulkanNative.GetBufferMemoryRequirements(_device, StagingBuffer, &memReq);

        uint memTypeIndex = FindMemoryType(
            memReq.MemoryTypeBits,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        MemoryAllocateInfo memInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReq.Size,
            MemoryTypeIndex = memTypeIndex,
        };

        result = VulkanNative.AllocateMemory(_device, &memInfo, null, out StagingMemory);
        if (result != Result.Success)
            throw new InvalidOperationException($"vkAllocateMemory 失败: {result}");

        // 检查 BindBufferMemory 返回值
        result = VulkanNative.BindBufferMemory(_device, StagingBuffer, StagingMemory, 0);
        if (result != Result.Success)
            throw new InvalidOperationException($"vkBindBufferMemory 失败: {result}");

        // 持久映射整段 staging（HOST_COHERENT 内存，写入经一致性语义自动对 GPU 可见）。
        // 只映射一次并长期复用，UploadSoftwareFrame 直接写 _stagingMapped，免去每帧 Map/Unmap 仪式开销。
        void* mapped = null;
        Result mapResult = VulkanNative.MapMemory(_device, StagingMemory, 0, memReq.Size, 0, &mapped);
        if (mapResult != Result.Success)
            throw new InvalidOperationException($"vkMapMemory（staging 持久映射）失败: {mapResult}");
        StagingMapped = mapped;

        // 必须记录 buffer 创建大小（requiredSize），不能记 memReq.Size（含对齐填充，偏大）：
        // staging 复用判断按「新 requiredSize ≤ 已记录 Size」比较，记大会放行超出 VkBuffer 实际
        // 范围的 CmdCopyBufferToImage 读取（validation error / UB）。
        StagingBufferSize = requiredSize;
    }

    /// <summary>释放指定槽保活的源图像引用（无保活则无操作）。</summary>
    private void ReleaseSlotSource(int slot)
    {
        if (_slotSources[slot] is { } src)
        {
            _slotSources[slot] = null;
            src.Release();
        }
    }

    private uint FindMemoryType(uint typeFilter, MemoryPropertyFlags properties)
    {
        PhysicalDeviceMemoryProperties memProps;
        VulkanNative.GetPhysicalDeviceMemoryProperties(_physicalDevice, &memProps);
        for (int i = 0; i < memProps.MemoryTypeCount; i++)
        {
            if ((typeFilter & (1u << i)) != 0 &&
                (memProps.MemoryTypes[i].PropertyFlags & properties) == properties)
                return (uint)i;
        }
        throw new InvalidOperationException("未找到合适的 Vulkan 内存类型。");
    }

    /// <summary>
    /// 记录图像布局转换的 Pipeline Barrier。
    /// </summary>
    /// <param name="image">目标图像。</param>
    /// <param name="oldLayout">旧布局。</param>
    /// <param name="newLayout">新布局。</param>
    /// <param name="srcAccess">源访问掩码（前一阶段的写入操作）。</param>
    /// <param name="dstAccess">目标访问掩码（后续阶段的读取/写入操作）。</param>
    /// <param name="srcStageMask">源管线阶段（前一操作发生在哪个阶段）。</param>
    /// <param name="dstStageMask">目标管线阶段（后续操作发生在哪个阶段）。</param>
    private void TransitionImageLayout(
        Image image, ImageLayout oldLayout, ImageLayout newLayout,
        AccessFlags srcAccess, AccessFlags dstAccess,
        PipelineStageFlags srcStageMask, PipelineStageFlags dstStageMask)
    {
        ImageSubresourceRange range = new()
        {
            AspectMask = ImageAspectFlags.ColorBit,
            BaseMipLevel = 0,
            LevelCount = 1,
            BaseArrayLayer = 0,
            LayerCount = 1,
        };

        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = srcAccess,
            DstAccessMask = dstAccess,
            OldLayout = oldLayout,
            NewLayout = newLayout,
            SrcQueueFamilyIndex = ~0u,
            DstQueueFamilyIndex = ~0u,
            Image = image,
            SubresourceRange = range,
        };

        VulkanNative.CmdPipelineBarrier(
            _commandBuffer,
            srcStageMask,
            dstStageMask,
            0, 0, null, 0, null, 1, &barrier);
    }

    private void ReleaseSessionResources()
    {
        if (_device.Handle != 0)
            VulkanNative.DeviceWaitIdle(_device);

        _shaderPipeline?.Dispose();
        _shaderPipeline = null;

        // NV12->RGBA 转换器：与 Shader 管线同生命周期（Attach 创建），此处对称释放。
        _nv12Converter?.Dispose();
        _nv12Converter = null;

        foreach (var s in _frameImageAvailable)
            if (s.Handle != 0) VulkanNative.DestroySemaphore(_device, s, null);
        _frameImageAvailable = [];
        foreach (var f in _frameFences)
            if (f.Handle != 0) VulkanNative.DestroyFence(_device, f, null);
        _frameFences = [];
        if (_frameInFlight.Length > 0) Array.Clear(_frameInFlight);
        _frameCommandBuffers = [];
        foreach (var s in _renderFinishedSemaphores)
            if (s.Handle != 0) VulkanNative.DestroySemaphore(_device, s, null);
        _renderFinishedSemaphores = [];

        // DeviceWaitIdle 已保证全部在途 GPU 工作完成：先释放各槽保活的源图像引用，再逐槽销毁 staging。
        for (int i = 0; i < FrameRingSize; i++)
        {
            ReleaseSlotSource(i);

            if (_stagingBuffers[i].Handle != 0)
            {
                if (_stagingMappeds[i] != null)
                {
                    VulkanNative.UnmapMemory(_device, _stagingMemories[i]);
                    _stagingMappeds[i] = null;
                }
                VulkanNative.DestroyBuffer(_device, _stagingBuffers[i], null);
                _stagingBuffers[i] = default;
            }
            if (_stagingMemories[i].Handle != 0)
            { VulkanNative.FreeMemory(_device, _stagingMemories[i], null); _stagingMemories[i] = default; }
            _stagingBufferSizes[i] = 0;

            if (_stagingImages[i].Handle != 0)
            { VulkanNative.DestroyImage(_device, _stagingImages[i], null); _stagingImages[i] = default; }
            if (_stagingImageMems[i].Handle != 0)
            { VulkanNative.FreeMemory(_device, _stagingImageMems[i], null); _stagingImageMems[i] = default; }
            _stagingImageWs[i] = 0;
            _stagingImageHs[i] = 0;
            _stagingImageFormats[i] = default;
        }

        if (_swapchain.Handle != 0)
        { VulkanNative.DestroySwapchainKHR(_device, _swapchain, null); _swapchain = default; }
        _swapchainImages = [];

        _frameProducer?.Dispose();
        _frameProducer = null;

        if (_surface.Handle != 0)
        { VulkanNative.DestroySurfaceKHR(_instance, _surface, null); _surface = default; }

        if (_commandPool.Handle != 0)
        { VulkanNative.DestroyCommandPool(_device, _commandPool, null); _commandPool = default; }
    }
}
