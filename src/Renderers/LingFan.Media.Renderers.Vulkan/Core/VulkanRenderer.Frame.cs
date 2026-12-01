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
        // 硬解帧的跨队列同步信号量（video 队列解码完成 -> graphics 队列采样前等待）；软帧为空句柄。
        Semaphore decodeDoneSem = default;

        // YUV 软帧走 GPU Shader 路径：由 Fragment Shader 采样 Y/U/V 平面并完成 YUV->RGB 转换，
        // 彻底消除 CPU 端逐像素转换。该路径使用 RenderPass，不需要 Transfer 布局屏障。
        if (frame.Resource is SoftwareFrameResource swYuv && IsYuvFormat(swYuv.Format))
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
            // 例外：硬解 DPB（VulkanVideoFrameResource）走 YCbCr RenderPass 路径，首阶段为
            // DPB 布局屏障（AllCommands），waitStage 须 ColorAttachmentOutput（见 usedShaderPath 置位）。
            bool dpbYcbcrPath = frame.Resource is VulkanVideoFrameResource;
            TransitionImageLayout(swapchainImage, ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
                AccessFlags.None, AccessFlags.TransferWriteBit,
                dpbYcbcrPath ? PipelineStageFlags.ColorAttachmentOutputBit : PipelineStageFlags.TransferBit,
                PipelineStageFlags.TransferBit);

            switch (frame.Resource)
            {
                case SoftwareFrameResource sw:
                    long tConv = Stopwatch.GetTimestamp();
                    UploadSoftwareFrame(sw, swapchainImage);
                    _profConvertTicks += Stopwatch.GetTimestamp() - tConv;
                    break;
                case VulkanImageResource vk:
                    BlitVulkanImageResource(vk, swapchainImage);
                    break;
                case VulkanVideoFrameResource vvfr:
                    // 硬解 DPB 的 NV12 VkImage -> 经中性转换器（GPUShare.Vulkan）转 RGBA -> 再 blit 到 SwapChain。
                    // 零拷贝、GPU 内 YUV->RGB，无 CPU 回读；转换器与下游 SwapChain 同格式以走零缩放 Copy 快路径。
                    // 走 YCbCr 整图采样路径：部分驱动视频格式支持集 flags=0 不含 MUTABLE，
                    // per-plane R8/R8G8 视图不可建（VUID-12397/01564）；整图多平面视图 + YCbCr 采样器
                    // 一次 texture() 取回转换后 RGB，无需 MUTABLE。
                    if (_nv12Converter is null)
                        throw new InvalidOperationException("NV12→RGBA 转换器未初始化（Attach 失败）。");
                    decodeDoneSem = vvfr.DecodeDoneSemaphore; // 跨队列依赖：等待 video 队列解码写入完成
                    // 首阶段是 RenderPass 前的 DPB 布局屏障（AllCommands->FragmentShader），
                    // imgAvail 等待阶段须覆盖它（ColorAttachmentOutput 不覆盖屏障，会 00067/09600）。
                    usedShaderPath = true;
                    // 按目标矩形尺寸渲染（非源尺寸）：YCbCr 采样在片元阶段按输出分辨率取样，
                    // GPU 负载随输出像素数而非源像素数；源尺寸中转再 blit 缩放在大源小目标时开销显著。
                    ComputeBlitRects(vvfr.Width, vvfr.Height, (int)_swapchainExtent.Width, (int)_swapchainExtent.Height, ScaleMode,
                        out int hsX, out int hsY, out int hsW, out int hsH,
                        out int hdX, out int hdY, out int hdW, out int hdH, out bool hClearBars);
                    long tYcbcr = Stopwatch.GetTimestamp();
                    // UniformToFill 的源裁剪经 push constant 传入采样坐标（纹理左下原点）：
                    // 只采样 cover 裁剪区，GPU 负载仍随输出像素数；Uniform/Fill 源矩形=全帧。
                    float uvSX = (float)hsW / vvfr.Width, uvSY = (float)hsH / vvfr.Height;
                    float uvOX = (float)hsX / vvfr.Width;
                    float uvOY = 1f - (float)(hsY + hsH) / vvfr.Height;
                    _nv12Converter.ConvertViaYcbcr(_commandBuffer, vvfr.Image, vvfr.CurrentLayout, (uint)vvfr.SlotIndex,
                        (uint)hdW, (uint)hdH, _swapchainFormat, _frameIndex, out var rgbaImage,
                        uvSX, uvSY, uvOX, uvOY);
                    // 信箱/裁剪：Uniform 的黑边与 UniformToFill 的源裁剪在 blit 矩形中体现（与软帧路径同源手法）。
                    if (hClearBars)
                        ClearSwapchainToBlack(swapchainImage);
                    CopyRgbaRectToSwapchain(rgbaImage, hdX, hdY, hdW, hdH, swapchainImage);
                    _profConvertTicks += Stopwatch.GetTimestamp() - tYcbcr;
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

        // 硬解帧：额外等待解码完成信号量（video 队列 -> graphics 队列跨队列依赖），
        // waitDstStageMask = FragmentShaderBit（着色器采样为首个真正读取 DPB 的阶段）。
        if (decodeDoneSem.Handle != 0)
        {
            Semaphore[] waits = { imgAvail, decodeDoneSem };
            PipelineStageFlags[] waitStages = { waitStage, PipelineStageFlags.FragmentShaderBit };
            fixed (Semaphore* pWaits = waits)
            fixed (PipelineStageFlags* pStages = waitStages)
            {
                SubmitInfo submitInfo = new()
                {
                    SType = StructureType.SubmitInfo,
                    WaitSemaphoreCount = 2,
                    PWaitSemaphores = pWaits,
                    PWaitDstStageMask = pStages,
                    CommandBufferCount = 1,
                    PCommandBuffers = &cmd,
                    SignalSemaphoreCount = 1,
                    PSignalSemaphores = &renderFin,
                };
                result = VulkanNative.QueueSubmit(_queue, 1, &submitInfo, (nint)fence.Handle);
            }
        }
        else
        {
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
            result = VulkanNative.QueueSubmit(_queue, 1, &submitInfo, (nint)fence.Handle);
        }
        ThrowIfDeviceLost(result, "vkQueueSubmit"); // QueueSubmit 是 TDR 设备丢失最常见的浮现点
        if (result != Result.Success)
            throw new InvalidOperationException($"vkQueueSubmit 失败: {result}");
        _frameInFlight[_frameIndex] = true;
        if (decodeDoneSem.Handle != 0 && frame.Resource is VulkanVideoFrameResource decodedFrame)
        {
            decodedFrame.MarkDecodeWaitSubmitted();
            // 围栏交回解码器：帧 Dispose 时若 GPU 尚未读完 DPB 槽，解码器在复用前等待本围栏
            //（原由每帧 QueueWaitIdle 隐式保证，现由围栏显式保证）。
            decodedFrame.MarkRenderSubmitted((nint)_device.Handle, (nint)fence.Handle);
        }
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
        BlitVulkanImageResource(src.Image, src.Format, src.CurrentLayout,
            src.Width, src.Height, (uint)src.SubresourceIndex, dstImage);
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
            // 修正：此前直接 SrcOffsets=整源 -> DstOffsets=整目标（拉伸填满），
            // 未应用 ScaleMode（默认 Uniform 保比例）-> 竖屏视频在横屏窗口被拉变形。
            // 与软帧路径（UploadSoftwareFrame 的 ComputeBlitRects）对齐：按 ScaleMode 计算源/目标矩形，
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
