using System;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Silk.NET.Vulkan;
using LingFan.Media.Abstractions;

namespace LingFan.Media.GPUShare.Vulkan;

/// <summary>
/// 中性「外部格式 YCbCr -> RGBA」转换器（GPUShare.Vulkan，零反射 AOT 友好）。
/// 把 Android AHardwareBuffer 经 <c>VK_ANDROID_external_memory_android_hardware_buffer</c> 导入的
/// 外部格式（UNDEFINED + externalFormat）VkImage，用带 <c>VkSamplerYcbcrConversion</c> 的采样器
/// 在片元着色器内单次采样完成 YUV->RGB（转换由采样器在采样时执行，零 CPU 回读），
/// 输出 RGBA 目标图像供任意渲染器零拷贝 blit 上屏。
/// </summary>
/// <remarks>
/// <para><b>零拷贝语义</b>：AHB 图像仅能以 SAMPLED 用法创建（外部格式规范限制，无 TRANSFER 用法），
/// 故本转换器走「采样渲染」路径而非 blit：片元着色器经绑定 YCbCr 转换的采样器一次 <c>texture()</c>
/// 取回已转换 RGB（「1 GPU hop」，无 CPU 拷贝），写入调用方提供的 RGBA 目标（同 NV12 转换器交付约定：
/// 目标置于 <see cref="ImageLayout.TransferSrcOptimal"/>）。</para>
/// <para><b>规范要求</b>：同一 <c>VkSamplerYcbcrConversion</c> 须同时挂到采样器
/// （<c>SamplerCreateInfo.pNext=SamplerYcbcrConversionInfo</c>）与图像视图
/// （<c>ImageViewCreateInfo.pNext=SamplerYcbcrConversionInfo</c>）；描述符布局绑定为
/// <b>immutable sampler</b>（Y'CBCR 转换须在管线创建期固定）；转换参数（model/range/offset/components）
/// 逐字段取自 <c>vkGetAndroidHardwareBufferPropertiesANDROID</c> 返回的建议值，不自行猜测。</para>
/// <para><b>生命周期</b>：转换对象/采样器/描述符布局/管线按 externalFormat 缓存（同一视频流恒定）；
/// 视图为瞬态（每帧经 <see cref="CreateImageView"/> 创建、命令提交完成后 <see cref="DestroyImageView"/> 销毁）。</para>
/// <para><b>异步策略</b>：全部同步原生调用（无 I/O await），与 Present 的 sync-only 分类一致。</para>
/// <para><b>AOT</b>：仅依赖 Silk.NET 纯数据定义与已编译 SPIR-V（Shaders.g.cs，运行期零反射）；无 [DllImport]/反射。</para>
/// </remarks>
public sealed unsafe partial class VulkanYcbcrToRgbaConverter : IDisposable
{
    private readonly Device _device;
    private readonly PhysicalDevice _physicalDevice;
    private readonly ILogger? _logger;

    // 着色器模块 / 描述符 / 管线（按 externalFormat 缓存）
    private ShaderModule _vertModule;
    private ShaderModule _fragModule;
    private SamplerYcbcrConversion _ycbcrConversion;
    private Sampler _sampler;
    private DescriptorSetLayout _descriptorSetLayout;
    private DescriptorPool _descriptorPool;
    private DescriptorSet _descriptorSet;
    private PipelineLayout _pipelineLayout;
    private Pipeline _pipeline;
    private RenderPass _renderPass;

    /// <summary>当前 RenderPass（供持有方建帧缓冲；管线未建时为空句柄）。</summary>
    internal RenderPass RenderPassForFramebuffer => _renderPass;
    private Format _pipelineTargetFormat = (Format)0;
    private ulong _pipelineExternalFormat;      // 当前管线对应的 externalFormat（0=未建）
    private Format _pipelineSourceFormat = (Format)0;   // 具体格式入口的源多平面格式（0=未建）
    private SamplerYcbcrModelConversion _pipelineYcbcrModel;
    private SamplerYcbcrRange _pipelineYcbcrRange;

    private readonly HashSet<ulong> _externalFramebuffers = [];
    private bool _disposed;

    /// <summary>创建 YCbCr（AHB 外部格式）->RGBA 转换器（YCbCr 转换/管线等 GPU 资源在首次使用时惰性创建）。</summary>
    /// <param name="device">借用的 VkDevice（Dispose 不销毁，生命周期归外部共享设备）。</param>
    /// <param name="physicalDevice">借用的 VkPhysicalDevice（Dispose 不销毁）。</param>
    /// <param name="logger">可选日志器。</param>
    public VulkanYcbcrToRgbaConverter(Device device, PhysicalDevice physicalDevice, ILogger? logger = null)
    {
        _device = device;
        _physicalDevice = physicalDevice;
        _logger = logger;
    }

    /// <summary>
    /// 为 AHB 外部格式图像创建采样视图（format=UNDEFINED + YCbCr 转换 pNext，aspect=Color）。
    /// 调用方在命令提交完成后须经 <see cref="DestroyImageView"/> 销毁（视图为瞬态，不缓存）。
    /// </summary>
    public ImageView CreateImageView(Image ahbImage)
        => CreateImageViewCore(ahbImage, Format.Undefined, 0);

    /// <summary>
    /// 为<b>具体多平面格式</b>图像（NV12 DPB）创建整图多平面采样视图
    /// （format=源格式 + YCbCr 转换 pNext，aspect=Color，指定数组层）。
    /// 多平面视图格式与图像格式一致，不要求 MUTABLE_FORMAT（VUID-12397 仅约束格式不同的视图）。
    /// 调用方在命令提交完成后须经 <see cref="DestroyImageView"/> 销毁。
    /// </summary>
    /// <param name="nv12Image">NV12 多平面 VkImage（硬解 DPB）。</param>
    /// <param name="sourceFormat">源多平面格式（与图像创建格式一致）。</param>
    /// <param name="baseArrayLayer">DPB 槽对应的数组层。</param>
    /// <returns>整图多平面采样视图。</returns>
    public ImageView CreateMultiPlaneView(Image nv12Image, Format sourceFormat, uint baseArrayLayer)
        => CreateImageViewCore(nv12Image, sourceFormat, baseArrayLayer);

    private ImageView CreateImageViewCore(Image image, Format viewFormat, uint baseArrayLayer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_ycbcrConversion.Handle == 0)
            throw new InvalidOperationException("YCbCr 转换尚未创建（须先调用 EnsurePipeline）。");

        // 规范：外部格式视图 format=UNDEFINED；具体多平面格式视图 format=源格式（整图多平面视图）。
        // 两者均挂与采样器相同的 YCbCr 转换（VUID-06415）。
        var ycbcrInfo = new SamplerYcbcrConversionInfo
        {
            SType = StructureType.SamplerYcbcrConversionInfo,
            Conversion = _ycbcrConversion,
        };
        // usage 子集仅 Sampled：VIDEO_PROFILE_INDEPENDENT 图像的视图不得含 VIDEO_DECODE_SRC
        //（VUID-08335），亦避免继承图像 decode 用法触发多平面采样限制。
        ImageViewUsageCreateInfo viewUsage = new()
        {
            SType = StructureType.ImageViewUsageCreateInfo,
            PNext = &ycbcrInfo,
            Usage = ImageUsageFlags.SampledBit,
        };
        ImageViewCreateInfo vi = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = image,
            ViewType = ImageViewType.Type2D,
            Format = viewFormat,
            SubresourceRange = new ImageSubresourceRange
            {
                AspectMask = ImageAspectFlags.ColorBit,
                BaseMipLevel = 0,
                LevelCount = 1,
                BaseArrayLayer = baseArrayLayer,
                LayerCount = 1,
            },
            PNext = &viewUsage,
        };
        ImageView view;
        if (VulkanNative.CreateImageView(_device, &vi, null, out view) != Result.Success)
            throw new InvalidOperationException("vkCreateImageView（YCbCr 采样视图）失败。");
        return view;
    }

    /// <summary>销毁经 <see cref="CreateImageView"/> 创建的采样视图（须于命令提交完成后调用）。</summary>
    public void DestroyImageView(ImageView view)
    {
        if (_device.Handle == 0 || view.Handle == 0) return;
        VulkanNative.DestroyImageView(_device, view, null);
    }

    /// <summary>
    /// 把 AHB 外部格式源图像经 YCbCr 采样转换到<b>调用方提供的</b> RGBA 目标图像
    /// （同命令缓冲内记录；目标置于 <see cref="ImageLayout.TransferSrcOptimal"/>）。
    /// 供 <c>VulkanGpuFrameProducer</c> 导入 AHB 场景：RGBA 目标由调用方创建并拥有
    /// （交付 <c>VulkanImageResource</c>），本转换器不缓存、不持有该目标。
    /// </summary>
    /// <param name="cmd">正在记录的命令缓冲（调用方持有锁）。</param>
    /// <param name="ahbSource">AHB 导入的 VkImage（format=UNDEFINED + externalFormat）。</param>
    /// <param name="ahbView">经 <see cref="CreateImageView"/> 创建的采样视图。</param>
    /// <param name="width">宽度（像素）。</param>
    /// <param name="height">高度（像素）。</param>
    /// <param name="targetFormat">目标 RGBA 格式（须与下游 SwapChain 一致）。</param>
    /// <param name="rgbaTarget">调用方提供的 RGBA VkImage（转后处于 TransferSrcOptimal）。</param>
    /// <param name="rgbaView">调用方提供的 RGBA 图像视图（绑定临时帧缓冲）。</param>
    /// <returns>本次转换使用的 framebuffer，须随提交槽在 fence 完成后释放。</returns>
    public Framebuffer Convert(CommandBuffer cmd, Image ahbSource, ImageView ahbView, uint width, uint height, Format targetFormat, Image rgbaTarget, ImageView rgbaView)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_pipeline.Handle == 0)
            throw new InvalidOperationException("管线尚未创建（须先调用 EnsurePipeline）。");

        // 每槽独立 framebuffer 与描述符集，防止覆盖仍在 GPU 执行的上一帧。
        var framebuffer = default(Framebuffer);
        var descriptorSet = default(DescriptorSet);
        try
        {
            framebuffer = CreateExternalFramebuffer(rgbaView, width, height);
            descriptorSet = AllocateDescriptorSet();
            RenderInto(cmd, ahbSource, ahbView, width, height, rgbaTarget, framebuffer, descriptorSet);
            return framebuffer;
        }
        catch
        {
            if (descriptorSet.Handle != 0) ReleaseDescriptorSet(descriptorSet);
            if (framebuffer.Handle != 0) ReleaseExternalFramebuffer(framebuffer);
            throw;
        }
    }

    /// <summary>为外部转换创建槽内 framebuffer。</summary>
    /// <param name="view">目标图像视图。</param>
    /// <param name="width">目标宽度（像素）。</param>
    /// <param name="height">目标高度（像素）。</param>
    /// <returns>新建 framebuffer。</returns>
    internal Framebuffer CreateExternalFramebuffer(ImageView view, uint width, uint height)
    {
        ImageView attachment = view;
        FramebufferCreateInfo info = new()
        {
            SType = StructureType.FramebufferCreateInfo,
            RenderPass = _renderPass,
            AttachmentCount = 1,
            PAttachments = &attachment,
            Width = width,
            Height = height,
            Layers = 1,
        };
        if (VulkanNative.CreateFramebuffer(_device, &info, null, out Framebuffer framebuffer) != Result.Success)
            throw new InvalidOperationException("vkCreateFramebuffer（YCbCr 转换·外部 RGBA 目标）失败。");
        _externalFramebuffers.Add(framebuffer.Handle);
        return framebuffer;
    }

    /// <summary>在对应转换 fence 完成后销毁槽内 framebuffer。</summary>
    /// <param name="framebuffer">已完成提交的 framebuffer。</param>
    internal void ReleaseExternalFramebuffer(Framebuffer framebuffer)
    {
        if (framebuffer.Handle != 0) VulkanNative.DestroyFramebuffer(_device, framebuffer, null);
        _externalFramebuffers.Remove(framebuffer.Handle);
    }

    /// <summary>核心绘制：AHB 源 -> ShaderReadOnlyOptimal（采样），渲染进 RGBA 目标并置于 TransferSrcOptimal。</summary>
    private void RenderInto(CommandBuffer cmd, Image ahbSource, ImageView ahbView, uint width, uint height, Image rgbaImage, Framebuffer framebuffer, DescriptorSet dsToUse)
        => RenderIntoCore(cmd, ahbSource, ahbView, ImageLayout.Undefined, 0, width, height, rgbaImage, framebuffer, dsToUse);

    /// <summary>
    /// 具体多平面格式源（NV12 DPB）的转换绘制入口：源交付布局/数组层由调用方给定，
    /// 其余与 AHB 路径同构（整图多平面视图 + YCbCr 采样器一次取回 RGB）。
    /// </summary>
    /// <param name="cmd">正在记录的命令缓冲。</param>
    /// <param name="nv12Source">NV12 多平面源图像（硬解 DPB）。</param>
    /// <param name="nv12View">经 <see cref="CreateMultiPlaneView"/> 创建的整图采样视图。</param>
    /// <param name="srcLayout">源交付布局（硬解 DPB = VideoDecodeDpbKhr）。</param>
    /// <param name="baseArrayLayer">DPB 槽数组层。</param>
    /// <param name="width">宽度（像素）。</param>
    /// <param name="height">高度（像素）。</param>
    /// <param name="rgbaTarget">调用方提供的 RGBA 目标（转后 TransferSrcOptimal）。</param>
    /// <param name="framebuffer">绑定 rgbaTarget 视图的帧缓冲。</param>
    /// <param name="dsToUse">本帧绑定的描述符集（由调用方按帧环槽持有，见 <see cref="AllocateDescriptorSet"/>）。</param>
    /// <param name="uvScaleX">源采样横向跨度（归一化；1=全宽，UniformToFill 传 cover 裁剪比例）。</param>
    /// <param name="uvScaleY">源采样纵向跨度（归一化；1=全高）。</param>
    /// <param name="uvOffsetX">源采样横向起点（归一化，纹理坐标左下原点；0=左缘）。</param>
    /// <param name="uvOffsetY">源采样纵向起点（归一化，纹理坐标左下原点；0=底缘）。</param>
    public void ConvertMultiPlane(CommandBuffer cmd, Image nv12Source, ImageView nv12View, ImageLayout srcLayout,
        uint baseArrayLayer, uint width, uint height, Image rgbaTarget, Framebuffer framebuffer, DescriptorSet dsToUse,
        float uvScaleX = 1f, float uvScaleY = 1f, float uvOffsetX = 0f, float uvOffsetY = 0f)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_pipeline.Handle == 0)
            throw new InvalidOperationException("管线尚未创建（须先调用 EnsurePipelineForFormat）。");
        RenderIntoCore(cmd, nv12Source, nv12View, srcLayout, baseArrayLayer, width, height, rgbaTarget, framebuffer, dsToUse,
            uvScaleX, uvScaleY, uvOffsetX, uvOffsetY);
    }

    /// <summary>分配一枚与本转换器管线布局兼容的描述符集（供多帧在途按槽隔离；随描述符池一并释放）。</summary>
    /// <returns>新分配的描述符集；本转换器的描述符池尚未建立时为空句柄。</returns>
    public DescriptorSet AllocateDescriptorSet()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureDescriptorPoolAndSet();
        return AllocateDescriptorSetCore();
    }

    /// <summary>在 GPU 完成对应转换后归还槽内描述符集。</summary>
    public void ReleaseDescriptorSet(DescriptorSet descriptorSet)
    {
        if (descriptorSet.Handle == 0 || _descriptorPool.Handle == 0) return;
        Result result = VulkanNative.FreeDescriptorSets(_device, _descriptorPool, 1, &descriptorSet);
        if (result != Result.Success)
            throw new InvalidOperationException($"vkFreeDescriptorSets（YCbCr 转换槽）失败: {result}");
    }

    /// <summary>把 <paramref name="view"/> 写入 <paramref name="ds"/> 的唯一绑定（视图变更时调用；随绘制同步）。</summary>
    /// <param name="ds">目标描述符集。</param>
    /// <param name="view">本帧采样的源视图。</param>
    public void UpdateDescriptorSet(DescriptorSet ds, ImageView view)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        WriteDescriptorSetCore(ds, view);
    }

    private void RenderIntoCore(CommandBuffer cmd, Image source, ImageView sourceView, ImageLayout srcLayout,
        uint baseArrayLayer, uint width, uint height, Image rgbaImage, Framebuffer framebuffer, DescriptorSet dsToUse,
        float uvScaleX = 1f, float uvScaleY = 1f, float uvOffsetX = 0f, float uvOffsetY = 0f)
    {
        // 源 -> ShaderReadOnlyOptimal：写入方（外部解码器 / Vulkan video 队列）的写入
        // 用「全屏障」等价覆盖（src=AllCommands+MemoryWrite），与硬解 DPB 路径同源手法。
        TransitionImageLayout(cmd, source, srcLayout, ImageLayout.ShaderReadOnlyOptimal,
            AccessFlags.MemoryWriteBit, AccessFlags.ShaderReadBit,
            PipelineStageFlags.AllCommandsBit, PipelineStageFlags.FragmentShaderBit,
            ImageAspectFlags.ColorBit, baseArrayLayer);

        // RGBA 目标 -> ColorAttachmentOptimal（render pass loadOp=Clear）
        TransitionImageLayout(cmd, rgbaImage, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal,
            AccessFlags.None, AccessFlags.ColorAttachmentWriteBit,
            PipelineStageFlags.TopOfPipeBit, PipelineStageFlags.ColorAttachmentOutputBit,
            ImageAspectFlags.ColorBit);

        // 描述符集按帧环槽隔离：多帧在途时单份集合会在前一帧绘制尚未执行时被改写（非规范）。
        UpdateDescriptorSet(dsToUse, sourceView);

        var clear = new ClearColorValue { Float32_0 = 0, Float32_1 = 0, Float32_2 = 0, Float32_3 = 0 };
        var clearValue = new ClearValue { Color = clear };
        var rpBegin = new RenderPassBeginInfo
        {
            SType = StructureType.RenderPassBeginInfo,
            RenderPass = _renderPass,
            Framebuffer = framebuffer,
            RenderArea = new Rect2D { Offset = new Offset2D(0, 0), Extent = new Extent2D(width, height) },
            ClearValueCount = 1,
            PClearValues = &clearValue,
        };
        VulkanNative.CmdBeginRenderPass(cmd, &rpBegin, SubpassContents.Inline);
        VulkanNative.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _pipeline);

        Viewport viewport = new() { X = 0, Y = 0, Width = width, Height = height, MinDepth = 0f, MaxDepth = 1f };
        VulkanNative.CmdSetViewport(cmd, 0, 1, &viewport);
        Rect2D scissor = new() { Offset = new Offset2D(0, 0), Extent = new Extent2D(width, height) };
        VulkanNative.CmdSetScissor(cmd, 0, 1, &scissor);

        VulkanNative.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout,
            0, 1, &dsToUse, 0, null);
        // 源裁剪矩形（push constant，16 字节）：默认全帧；UniformToFill 时只采样 cover 裁剪区。
        float* crop = stackalloc float[4] { uvScaleX, uvScaleY, uvOffsetX, uvOffsetY };
        VulkanNative.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.FragmentBit, 0, 16, crop);
        VulkanNative.CmdDraw(cmd, 3, 1, 0, 0);
        VulkanNative.CmdEndRenderPass(cmd);

        // RGBA 目标 -> TransferSrcOptimal（供调用方 blit 到 SwapChain）
        TransitionImageLayout(cmd, rgbaImage, ImageLayout.ColorAttachmentOptimal, ImageLayout.TransferSrcOptimal,
            AccessFlags.ColorAttachmentWriteBit, AccessFlags.TransferReadBit,
            PipelineStageFlags.ColorAttachmentOutputBit, PipelineStageFlags.TransferBit,
            ImageAspectFlags.ColorBit);

        // DPB 槽的下一次解码仍以 VideoDecodeDpbKhr 为交付布局；采样结束后恢复源布局。
        // AHB 以 Undefined 交付，不使用 DPB 布局恢复路径。
        if (srcLayout == ImageLayout.VideoDecodeDpbKhr)
            TransitionImageLayout(cmd, source, ImageLayout.ShaderReadOnlyOptimal, srcLayout,
                AccessFlags.ShaderReadBit, AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit,
                PipelineStageFlags.FragmentShaderBit, PipelineStageFlags.AllCommandsBit,
                ImageAspectFlags.ColorBit, baseArrayLayer);
    }

    /// <summary>
    /// 释放转换器持有的 GPU 资源（管线 / RenderPass / 帧缓冲缓存 / 描述符 / 采样器 / 着色器模块等；幂等）。
    /// 不销毁借用的 VkDevice；源/目标图像与瞬态采样视图所有权归调用方，不在释放范围。
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_device.Handle == 0) return;

        foreach (ulong handle in _externalFramebuffers)
            VulkanNative.DestroyFramebuffer(_device, new Framebuffer(handle), null);
        _externalFramebuffers.Clear();
        ReleaseAll();
        if (_vertModule.Handle != 0) { VulkanNative.DestroyShaderModule(_device, _vertModule, null); _vertModule = default; }
        if (_fragModule.Handle != 0) { VulkanNative.DestroyShaderModule(_device, _fragModule, null); _fragModule = default; }
    }

    private void TransitionImageLayout(CommandBuffer cmd, Image image, ImageLayout oldLayout, ImageLayout newLayout,
        AccessFlags srcAccess, AccessFlags dstAccess, PipelineStageFlags srcStage, PipelineStageFlags dstStage,
        ImageAspectFlags aspect, uint baseArrayLayer = 0)
    {
        ImageSubresourceRange range = new()
        {
            AspectMask = aspect,
            BaseMipLevel = 0,
            LevelCount = 1,
            BaseArrayLayer = baseArrayLayer,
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
        VulkanNative.CmdPipelineBarrier(cmd, srcStage, dstStage, 0, 0, null, 0, null, 1, &barrier);
    }

    /// <summary>externalFormat 变化时的全量重建：按「管线 -> 布局 -> 描述符 -> 采样器/转换」依赖逆序释放。</summary>
    private void ReleaseAll()
    {
        if (_device.Handle == 0) return;
        ReleasePipelineAndRenderPass();
        if (_pipelineLayout.Handle != 0) { VulkanNative.DestroyPipelineLayout(_device, _pipelineLayout, null); _pipelineLayout = default; }
        if (_descriptorPool.Handle != 0) { VulkanNative.DestroyDescriptorPool(_device, _descriptorPool, null); _descriptorPool = default; }
        if (_descriptorSetLayout.Handle != 0) { VulkanNative.DestroyDescriptorSetLayout(_device, _descriptorSetLayout, null); _descriptorSetLayout = default; }
        ReleaseConversionAndSampler();
        _pipelineTargetFormat = (Format)0;
        _pipelineSourceFormat = (Format)0;
    }
}
