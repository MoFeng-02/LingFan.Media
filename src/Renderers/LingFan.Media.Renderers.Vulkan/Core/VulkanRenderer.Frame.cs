using System.Diagnostics;
using LingFan.Media.GPUShare.Vulkan;

namespace LingFan.Media.Renderers.Vulkan;

// VulkanRenderer 的 Frame 职责段（部分类，由 VulkanRenderer.cs 按职责拆分，编译期等价）。
// 字段与核心编排（ctor/Attach/Present/Clear/Detach/Dispose）在主文件；全部同步原生调用，_gate 串行化。
internal sealed unsafe partial class VulkanRenderer
{
    private void RecordAndSubmitFrame(VideoFrame frame, uint imageIndex)
    {
        Image swapchainImage = _swapchainImages[imageIndex];

        CommandBufferBeginInfo beginInfo = new()
        {
            SType = StructureType.CommandBufferBeginInfo,
            Flags = CommandBufferUsageFlags.OneTimeSubmitBit,
        };
        // 检查 BeginCommandBuffer 返回值
        Result result = VulkanNative.BeginCommandBuffer(_commandBuffer, ref beginInfo);
        if (result != Result.Success)
            throw new InvalidOperationException($"vkBeginCommandBuffer 失败: {result}");

        bool swapchainIsBgra = _swapchainFormat == Format.B8G8R8A8Unorm;
        bool usedShaderPath = false;

        // YUV 软帧走 GPU Shader 路径：由 Fragment Shader 采样 Y/U/V 平面并完成 YUV->RGB 转换，
        // 彻底消除 CPU 端逐像素转换。该路径使用 RenderPass，不需要 Transfer 布局屏障。
        if (frame.Resource is ISoftwareFrameResource swYuv && IsYuvFormat(swYuv.Format))
        {
            usedShaderPath = true;
            long tConv = Stopwatch.GetTimestamp();
            RenderYuvSoftwareFrame(swYuv, imageIndex, swapchainIsBgra);
            _profConvertTicks += Stopwatch.GetTimestamp() - tConv;
        }
        else
        {
            // Transfer 路径：BGRA/RGBA 软帧与 GPU 纹理零拷贝 Present。
            // Undefined->TransferDst 首屏障 srcStage 必须等于信号量 waitDstStageMask（TransferBit），
            // 才能与 imageAvailable 信号量的等待形成依赖链。
            TransitionImageLayout(swapchainImage, ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
                AccessFlags.None, AccessFlags.TransferWriteBit,
                PipelineStageFlags.TransferBit, PipelineStageFlags.TransferBit);

            switch (frame.Resource)
            {
                case ISoftwareFrameResource sw:
                    long tConv = Stopwatch.GetTimestamp();
                    UploadSoftwareFrame(sw, swapchainImage);
                    _profConvertTicks += Stopwatch.GetTimestamp() - tConv;
                    break;
                case VulkanImageResource vk:
                    BlitVulkanImageResource(vk, swapchainImage);
                    break;
                default:
                    throw new NotSupportedException(
                        $"不支持的帧资源类型：{frame.Resource?.GetType().Name ?? "null"}。");
            }

            // TransferDst->PresentSrc，srcStage=Transfer（前一阶段写入），dstStage=BottomOfPipe（presentation engine 读取）
            TransitionImageLayout(swapchainImage, ImageLayout.TransferDstOptimal, ImageLayout.PresentSrcKhr,
                AccessFlags.TransferWriteBit, AccessFlags.MemoryReadBit,
                PipelineStageFlags.TransferBit, PipelineStageFlags.BottomOfPipeBit);
        }

        // 检查 EndCommandBuffer 返回值
        result = VulkanNative.EndCommandBuffer(_commandBuffer);
        if (result != Result.Success)
            throw new InvalidOperationException($"vkEndCommandBuffer 失败: {result}");

        // 提交
        CommandBuffer cmd = _commandBuffer;
        Semaphore imgAvail = _frameImageAvailable[_frameIndex];
        Semaphore renderFin = _renderFinishedSemaphores[imageIndex];
        // 本槽围栏——本次提交 signal，下次复用本槽时等待（替代每帧 QueueWaitIdle）
        Fence fence = _frameFences[_frameIndex];
        // Shader 路径首阶段为 ColorAttachmentOutput（RenderPass 写 color attachment），
        // Transfer 路径首阶段为 Transfer（Copy/Blit/LayoutTransition）。waitStage 必须与首阶段一致。
        PipelineStageFlags waitStage = usedShaderPath
            ? PipelineStageFlags.ColorAttachmentOutputBit
            : PipelineStageFlags.TransferBit;

        SubmitInfo submitInfo = new()
        {
            SType = StructureType.SubmitInfo,
            WaitSemaphoreCount = 1,
            PWaitSemaphores = &imgAvail,
            PWaitDstStageMask = &waitStage,
            CommandBufferCount = 1,
            PCommandBuffers = &cmd,
            SignalSemaphoreCount = 1,
            PSignalSemaphores = &renderFin,
        };
        lock (_queueLock)
            result = VulkanNative.QueueSubmit(_queue, 1, &submitInfo, (nint)fence.Handle);
        ThrowIfDeviceLost(result, "vkQueueSubmit"); // QueueSubmit 是 TDR 设备丢失最常见的浮现点
        if (result != Result.Success)
            throw new InvalidOperationException($"vkQueueSubmit 失败: {result}");
        _frameInFlight[_frameIndex] = true;

        // GPU 零拷贝源图像寿命：blit/copy 在提交后仍读源 VkImage，而 Present 返回后帧即归池。
        // 保活一份引用把源图像寿命延长到同槽围栏等待完成（BeginFrameRing 释放），防止 GPU 仍在读时销毁。
        // 软帧数据已在提交前拷入 staging，GPU 提交后不再读源帧，无需保活。
        if (frame.Resource is VulkanImageResource vkSrc && vkSrc.TryRetain())
            _slotSources[_frameIndex] = vkSrc;
    }

    /// <summary>
    /// Vulkan GPU 纹理零拷贝 Present 路径。
    /// 将 <see cref="VulkanImageResource"/> 的 <c>VkImage</c> blit/copy 到 SwapChain 图像。
    /// </summary>
    /// <remarks>
    /// <para>同尺寸且格式一致 -> <c>vkCmdCopyImage</c>（零缩放，与软帧 CopyBufferToImage 语义一致）；
    /// 尺寸不同（缩放）或格式不同（R/B 顺序 / UNORM 与 sRGB 之间 转换）-> <c>vkCmdBlitImage</c>（Linear 过滤，
    /// 与 D3D11 双线性缩放语义一致）。多平面 / 24 位格式（NV12/NV21/YUV*/RGB24）Vulkan blit 不支持。</para>
    /// <para>异步策略：同步原生调用（无 I/O await），符合 Present 的 sync-only 原则。</para>
    /// <para>AOT 兼容：无反射、无新增 P/Invoke（复用 Vortice 源生成 <c>LibraryImport</c> 绑定）。</para>
    /// </remarks>
    /// <summary>
    /// Vulkan GPU 纹理零拷贝 Present 路径（VulkanImageResource 重载）。
    /// 将 <see cref="VulkanImageResource"/> 的 <c>VkImage</c> blit/copy 到 SwapChain 图像。
    /// </summary>
    internal void BlitVulkanImageResource(VulkanImageResource src, Image dstImage)
    {
        // 源布局取自资源当前状态；原始重载先记录 旧布局 -> TransferSrcOptimal 屏障，再拷贝/缩放。
        // copy/blit 只读源图，不改变源布局，因此命令缓冲执行完成后源图最终处于 TransferSrcOptimal。
        BlitVulkanImageResource(src.Image, src.Format, src.CurrentLayout,
            src.Width, src.Height, (uint)src.SubresourceIndex, dstImage);
        // 与命令录制同步更新托管侧布局：Present 由 _gate 串行，后续 Present 的命令按队列提交序
        // 排在本命令缓冲之后，届时以 TransferSrcOptimal 为旧布局录制屏障与 GPU 实际布局一致。
        // 同一资源若被其它队列或渲染器并发使用，调用方须自行建立跨队列同步并串行化布局访问。
        src.UpdateCurrentLayout(ImageLayout.TransferSrcOptimal);
    }

    /// <summary>
    /// Vulkan GPU 纹理零拷贝 Present 路径（原始 Image 重载）。
    /// 将任意 RGBA 单平面 <c>VkImage</c> blit/copy 到 SwapChain 图像。
    /// 供硬解 NV12->RGBA 转换结果（<see cref="VulkanNv12ToRgbaConverter"/> 产出，已处 TransferSrcOptimal）上屏复用。
    /// 多平面 / 24 位格式（NV12/NV21/YUV*/RGB24）Vulkan blit 不支持，须先经 Shader 转码为 RGBA。
    /// </summary>
    internal void BlitVulkanImageResource(
        Image srcImage, PixelFormat srcFormat, ImageLayout srcCurrentLayout,
        int srcW, int srcH, Image dstImage)
    {
        BlitVulkanImageResource(srcImage, srcFormat, srcCurrentLayout, srcW, srcH, 0, dstImage);
    }

    internal void BlitVulkanImageResource(
        Image srcImage, PixelFormat srcFormat, ImageLayout srcCurrentLayout,
        int srcW, int srcH, uint subresourceIndex, Image dstImage)
    {
        uint dstW = _swapchainExtent.Width;
        uint dstH = _swapchainExtent.Height;

        // 仅支持单平面 BGRA32/RGBA32（NV12 等多平面格式已由上游转换器转码为 RGBA）。
        Format srcVkFormat = srcFormat switch
        {
            PixelFormat.BGRA32 => Format.B8G8R8A8Unorm,
            PixelFormat.RGBA32 => Format.R8G8B8A8Unorm,
            _ => throw new NotSupportedException(
                $"Vulkan GPU 纹理零拷贝仅支持 BGRA32/RGBA32 单平面格式（收到 {srcFormat}）。"),
        };

        // 源图像：交付布局 -> TransferSrcOptimal（生产者可能以其他布局交付）。
        // 转换结果已处 TransferSrcOptimal 时此屏障为本状态自转移（no-op 语义，安全）。
        TransitionImageLayout(srcImage, srcCurrentLayout, ImageLayout.TransferSrcOptimal,
            AccessFlags.None, AccessFlags.TransferReadBit,
            PipelineStageFlags.TransferBit, PipelineStageFlags.TransferBit);

        bool sameSize = (uint)srcW == dstW && (uint)srcH == dstH;
        if (sameSize && srcVkFormat == _swapchainFormat)
        {
            // 单平面、同尺寸、同格式 -> 直接 Image Copy（零缩放）
            ImageCopy region = new()
            {
                SrcSubresource = new ImageSubresourceLayers
                {
                    AspectMask = ImageAspectFlags.ColorBit,
                    MipLevel = 0,
                    BaseArrayLayer = subresourceIndex,
                    LayerCount = 1,
                },
                SrcOffset = new Offset3D(0, 0, 0),
                DstSubresource = new ImageSubresourceLayers
                {
                    AspectMask = ImageAspectFlags.ColorBit,
                    MipLevel = 0,
                    BaseArrayLayer = 0,
                    LayerCount = 1,
                },
                DstOffset = new Offset3D(0, 0, 0),
                Extent = new Extent3D((uint)srcW, (uint)srcH, 1),
            };
            VulkanNative.CmdCopyImage(_commandBuffer, srcImage, ImageLayout.TransferSrcOptimal,
                dstImage, ImageLayout.TransferDstOptimal, 1, &region);
        }
        else
        {
            // 尺寸不同（缩放）或格式不同（R/B 顺序 / UNORM 与 sRGB 之间 转换）-> Blit（Linear 过滤）
            // 与软帧路径（UploadSoftwareFrame）对齐：按 ScaleMode 计算源/目标矩形，
            // Uniform 时先清黑底留信箱边（Fill=拉伸满、Uniform=居中保比例黑边、UniformToFill=cover 裁剪）。
            ComputeBlitRects(srcW, srcH, (int)dstW, (int)dstH, ScaleMode,
                out int sX, out int sY, out int sW, out int sH,
                out int dX, out int dY, out int dW, out int dH, out bool clearBars);

            if (clearBars)
            {
                // 信箱模式：先清黑底，再 blit 居中 fit 矩形，四周留黑边（与软帧路径同源手法）。
                ClearColorValue cc = new() { Float32_0 = 0, Float32_1 = 0, Float32_2 = 0, Float32_3 = 0 };
                ImageSubresourceRange range = new()
                {
                    AspectMask = ImageAspectFlags.ColorBit,
                    BaseMipLevel = 0,
                    LevelCount = 1,
                    BaseArrayLayer = 0,
                    LayerCount = 1,
                };
                VulkanNative.CmdClearColorImage(_commandBuffer, dstImage, ImageLayout.TransferDstOptimal, &cc, 1, &range);
            }

            ImageBlit blit = new()
            {
                SrcSubresource = new ImageSubresourceLayers
                {
                    AspectMask = ImageAspectFlags.ColorBit,
                    MipLevel = 0,
                    BaseArrayLayer = subresourceIndex,
                    LayerCount = 1,
                },
                DstSubresource = new ImageSubresourceLayers
                {
                    AspectMask = ImageAspectFlags.ColorBit,
                    MipLevel = 0,
                    BaseArrayLayer = 0,
                    LayerCount = 1,
                },
            };
            blit.SrcOffsets[0] = new Offset3D(sX, sY, 0);
            blit.SrcOffsets[1] = new Offset3D(sX + sW, sY + sH, 1);
            blit.DstOffsets[0] = new Offset3D(dX, dY, 0);
            blit.DstOffsets[1] = new Offset3D(dX + dW, dY + dH, 1);
            VulkanNative.CmdBlitImage(_commandBuffer, srcImage, ImageLayout.TransferSrcOptimal,
                dstImage, ImageLayout.TransferDstOptimal, 1, &blit, Filter.Linear);
        }
    }

    /// <summary>
    /// 把按目标矩形尺寸渲染的 RGBA 中转图整幅拷贝到 SwapChain 的目标矩形（同格式同尺寸走 Copy，无过滤）。
    /// 中转图处 TransferSrcOptimal，SwapChain 图像处 TransferDstOptimal（调用方保证）。
    /// </summary>
    /// <param name="srcImage">RGBA 中转图（尺寸 = 目标矩形尺寸）。</param>
    /// <param name="dstX">目标矩形左上角 X（SwapChain 像素）。</param>
    /// <param name="dstY">目标矩形左上角 Y（SwapChain 像素）。</param>
    /// <param name="dstW">目标矩形宽（= 中转图宽）。</param>
    /// <param name="dstH">目标矩形高（= 中转图高）。</param>
    /// <param name="swapchainImage">SwapChain 当前图像（TransferDstOptimal）。</param>
    private void CopyRgbaRectToSwapchain(Image srcImage, int dstX, int dstY, int dstW, int dstH, Image swapchainImage)
    {
        ImageCopy copy = new()
        {
            SrcSubresource = new ImageSubresourceLayers
            {
                AspectMask = ImageAspectFlags.ColorBit,
                MipLevel = 0,
                BaseArrayLayer = 0,
                LayerCount = 1,
            },
            SrcOffset = new Offset3D(0, 0, 0),
            DstSubresource = new ImageSubresourceLayers
            {
                AspectMask = ImageAspectFlags.ColorBit,
                MipLevel = 0,
                BaseArrayLayer = 0,
                LayerCount = 1,
            },
            DstOffset = new Offset3D(dstX, dstY, 0),
            Extent = new Extent3D((uint)dstW, (uint)dstH, 1),
        };
        VulkanNative.CmdCopyImage(_commandBuffer, srcImage, ImageLayout.TransferSrcOptimal,
            swapchainImage, ImageLayout.TransferDstOptimal, 1, &copy);
    }

    /// <summary>把 SwapChain 当前图像整幅清黑（信箱黑边；图像须处 TransferDstOptimal）。</summary>
    /// <param name="swapchainImage">SwapChain 当前图像（TransferDstOptimal）。</param>
    private void ClearSwapchainToBlack(Image swapchainImage)
    {
        ClearColorValue cc = new() { Float32_0 = 0, Float32_1 = 0, Float32_2 = 0, Float32_3 = 0 };
        ImageSubresourceRange range = new()
        {
            AspectMask = ImageAspectFlags.ColorBit,
            BaseMipLevel = 0,
            LevelCount = 1,
            BaseArrayLayer = 0,
            LayerCount = 1,
        };
        VulkanNative.CmdClearColorImage(_commandBuffer, swapchainImage, ImageLayout.TransferDstOptimal, &cc, 1, &range);
    }

    // Clear

    /// <summary>
    /// 有头呈现的「Present->上屏」延迟：swapchain 用 FIFO（严格 vsync），即一个刷新周期。
    /// </summary>
    private static readonly TimeSpan PresentationLatencyValue = TimeSpan.FromMilliseconds(16.67);

    /// <inheritdoc />
    /// <remarks>
    /// FIFO 呈现模式（<c>PresentModeKHR.FifoKhr</c>）下 Present 受 vsync 门控，队列满时阻塞，
    /// 因此「Present->上屏」= 一个刷新周期，按 60Hz 近似 16.67ms。返回零会让同步器永不给提前窗口，
    /// 全程系统性晚一帧。
    /// </remarks>
    public TimeSpan PresentationLatency => PresentationLatencyValue;

    private static void CopyStrided(ReadOnlySpan<byte> src, Span<byte> dst, int width, int height, int rowPitch)
    {
        int dstRowLen = width * 4;
        for (int y = 0; y < height; y++)
            src.Slice(y * rowPitch, dstRowLen).CopyTo(dst.Slice(y * dstRowLen, dstRowLen));
    }

    private static void SwapRbAndCopy(ReadOnlySpan<byte> src, Span<byte> dst, int width, int height, int rowPitch)
    {
        int dstRowLen = width * 4;
        // 逐行用 uint 位运算整体交换 R/B 通道，消除逐字节 8 次边界检查（每行宽度必为 4 的倍数）。
        // 小端内存布局 [B,G,R,A] = B | (G<<8) | (R<<16) | (A<<24)；交换 R 与 B，保留 G/A。
        for (int y = 0; y < height; y++)
        {
            var srcRow = src.Slice(y * rowPitch, dstRowLen);
            var dstRow = dst.Slice(y * dstRowLen, dstRowLen);
            var srcU = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(srcRow);
            var dstU = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(dstRow);
            for (int i = 0; i < srcU.Length; i++)
            {
                uint v = srcU[i];
                dstU[i] = (v & 0xFF00FF00u) | ((v & 0x00FF0000u) >> 16) | ((v & 0x000000FFu) << 16);
            }
        }
    }
}
