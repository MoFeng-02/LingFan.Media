using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Silk.NET.Vulkan;
using LingFan.Media.Abstractions;

namespace LingFan.Media.GPUShare.Vulkan;

/// <summary>
/// 中性 NV12->RGBA 转换器（GPUShare.Vulkan，零反射 AOT 友好）。
/// 把外部 NV12 <c>VkImage</c>（Vulkan 硬解 DPB / 导入的 VAAPI·Android NV12 纹理）经片元着色器转 RGBA，
/// 供任意渲染器零拷贝 blit 上屏。复用 <c>yuv.frag</c> 的 NV12 数学（binding0=Y、binding1=UV）。
/// </summary>
/// <remarks>
/// <para><b>零拷贝语义</b>：仅对 NV12 源建两个平面视图（PLANE_0->R8 Y、PLANE_1->R8G8 UV）绑定描述符，
/// 着色器在 GPU 内完成 YUV->RGB，无任何 CPU 回读（YUV->RGB 一律在 GPU 片元着色器内完成）。</para>
/// <para><b>复用</b>：Vulkan 硬解路径的渲染器在 Present 时调用 <see cref="Convert(CommandBuffer, Image, ImageLayout, uint, uint, uint, Format, out Image)"/>，把解码 DPB 的 NV12 图像转 RGBA；
/// <c>VulkanGpuFrameProducer</c> 导入 NV12 外部纹理后亦可调本转换器产出 RGBA 资源——单一 NV12->RGBA 归宿，
/// 渲染器保持 RGBA-only（与 GPUShare.D3D11.D3D11Nv12ToRgbaConverter 对称）。</para>
/// <para><b>异步策略</b>：全部同步原生调用（无 I/O await），与 Present 的 sync-only 分类一致。</para>
/// <para><b>AOT</b>：仅依赖 Silk.NET 纯数据定义与已编译 SPIR-V（Shaders.g.cs，运行期零反射）；无 [DllImport]/反射。</para>
/// </remarks>
public sealed unsafe partial class VulkanNv12ToRgbaConverter : IDisposable
{
    private readonly Device _device;
    private readonly PhysicalDevice _physicalDevice;
    private readonly ILogger? _logger;

    // 着色器模块 / 描述符 / 管线
    private ShaderModule _vertModule;
    private ShaderModule _fragModule;
    private Sampler _sampler;
    private DescriptorSetLayout _descriptorSetLayout;
    private DescriptorPool _descriptorPool;
    private DescriptorSet _descriptorSet;
    private PipelineLayout _pipelineLayout;
    private Pipeline _pipeline;
    private RenderPass _renderPass;
    private Framebuffer _framebuffer;
    private Format _pipelineTargetFormat = (Format)0;

    // 离屏 RGBA 目标（按尺寸/格式缓存）
    private Image _rgbaImage;
    private DeviceMemory _rgbaMemory;
    private ImageView _rgbaView;
    private uint _rgbaW, _rgbaH;
    private Format _rgbaFormat = (Format)0;

    // NV12 平面视图缓存（按 (源图像句柄, layer)；DPB 为单一 arrayed 图像，各槽 = 不同层，故按层区分）。
    // 视图在命令记录后即被 GPU 引用，须存活至命令执行完毕（渲染器每帧 QueueWaitIdle），故缓存而非每帧销毁。
    private readonly Dictionary<(ulong ImageHandle, uint Layer), (ImageView Y, ImageView UV)> _planeViews = new();
    private readonly HashSet<ulong> _externalFramebuffers = [];

    private bool _disposed;

    // 推送常量：vec4 srcCrop + int format + int isBgra + int flipY + int pad = 32 字节
    [StructLayout(LayoutKind.Explicit, Size = 32)]
    private struct PushConstants
    {
        [FieldOffset(0)] public fixed float SrcCrop[4];
        [FieldOffset(16)] public int Format;
        [FieldOffset(20)] public int IsBgra;
        [FieldOffset(24)] public int FlipY;
        [FieldOffset(28)] public int Pad;
    }

    private const int FormatNv12 = 2;

    /// <summary>创建 NV12->RGBA 转换器（管线/目标等 GPU 资源在首次转换时惰性创建）。</summary>
    /// <param name="device">借用的 VkDevice（Dispose 不销毁，生命周期归外部共享设备）。</param>
    /// <param name="physicalDevice">借用的 VkPhysicalDevice（查询内存类型用，Dispose 不销毁）。</param>
    /// <param name="logger">可选日志器。</param>
    public VulkanNv12ToRgbaConverter(Device device, PhysicalDevice physicalDevice, ILogger? logger = null)
    {
        _device = device;
        _physicalDevice = physicalDevice;
        _logger = logger;
    }

    /// <summary>
    /// 把 NV12 源图像转成内部缓存的 RGBA 目标图像（同命令缓冲内记录；目标置于 <see cref="ImageLayout.TransferSrcOptimal"/> 供调用方 blit）。
    /// 用于渲染器硬解 DPB 路径（目标由本转换器内部持有并按尺寸/格式缓存）。
    /// </summary>
    /// <param name="cmd">正在记录的命令缓冲（调用方持有 _gate 锁）。</param>
    /// <param name="nv12Source">NV12 VkImage（硬解 DPB 或导入纹理），格式须为 multi-planar NV12。</param>
    /// <param name="srcLayout">源图像交付时的布局（Vulkan 硬解 DPB 传 VideoDecodeDpbKhr；导入纹理传 Undefined）。</param>
    /// <param name="baseArrayLayer">源 NV12 平面所在的基础数组层（数组形态 DPB/导入纹理传对应层；单层图像传 0）。平面视图按（图像句柄, 层）缓存。</param>
    /// <param name="width">源/目标宽度（像素）。</param>
    /// <param name="height">源/目标高度（像素）。</param>
    /// <param name="targetFormat">目标 RGBA 格式（须与下游 SwapChain 格式一致，避免 blit 跨 R/B 顺序）；通常为 B8G8R8A8Unorm / R8G8B8A8Unorm。</param>
    /// <param name="rgbaTarget">转出的 RGBA VkImage（转后处于 TransferSrcOptimal）。</param>
    public void Convert(CommandBuffer cmd, Image nv12Source, ImageLayout srcLayout, uint baseArrayLayer, uint width, uint height, Format targetFormat, out Image rgbaTarget)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsurePipeline(targetFormat);
        EnsureRgbaTarget(width, height, targetFormat);
        EnsureFramebuffer();
        EnsurePlaneViews(nv12Source, baseArrayLayer);

        RenderInto(cmd, nv12Source, _planeViews[(nv12Source.Handle, baseArrayLayer)], srcLayout, width, height, _rgbaImage, _framebuffer, baseArrayLayer);
        rgbaTarget = _rgbaImage;
    }

    /// <summary>
    /// 把 NV12 源图像转成<b>调用方提供的</b> RGBA 目标图像（同命令缓冲内记录；目标置于 <see cref="ImageLayout.TransferSrcOptimal"/>）。
    /// 用于 <c>VulkanGpuFrameProducer</c> 导入 NV12 外部纹理场景：RGBA 目标由调用方创建并拥有（交付 <c>VulkanImageResource</c>），
    /// 转换器不缓存、不持有该目标（避免与内部离屏目标冲突）。平面视图须经 <see cref="CreatePlaneViews(Image, bool)"/> 创建、
    /// 命令提交完成后经 <see cref="DestroyPlaneViews"/> 销毁。
    /// </summary>
    /// <param name="cmd">正在记录的命令缓冲（调用方持有锁）。</param>
    /// <param name="nv12Source">NV12 VkImage。</param>
    /// <param name="planeViews">调用方经 <see cref="CreatePlaneViews(Image, bool)"/> 创建的 Y/UV 平面视图（提交完成后经 <see cref="DestroyPlaneViews"/> 销毁）。</param>
    /// <param name="srcLayout">NV12 源交付布局（导入纹理传 Undefined）。</param>
    /// <param name="width">宽度（像素）。</param>
    /// <param name="height">高度（像素）。</param>
    /// <param name="targetFormat">目标 RGBA 格式（须与下游 SwapChain 一致）。</param>
    /// <param name="rgbaTarget">调用方提供的 RGBA VkImage（转后处于 TransferSrcOptimal）。</param>
    /// <param name="rgbaView">调用方提供的 RGBA 图像视图（绑定临时帧缓冲）。</param>
    /// <param name="drainImports">目标格式变化前完成旧转换的回调；全部成功回收时返回 true。</param>
    /// <returns>本次转换使用的 framebuffer，须随提交槽在 fence 完成后释放。</returns>
    public Framebuffer Convert(CommandBuffer cmd, Image nv12Source, (ImageView Y, ImageView UV) planeViews, ImageLayout srcLayout, uint width, uint height, Format targetFormat, Image rgbaTarget, ImageView rgbaView, Func<bool>? drainImports = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_pipelineTargetFormat != targetFormat && _renderPass.Handle != 0 &&
            (drainImports is null || !drainImports()))
            throw new InvalidOperationException("NV12 转换目标格式变化时，旧转换尚未完成。");
        EnsurePipeline(targetFormat);

        // 帧槽的描述符与 framebuffer 由调用方持有至对应 GPU 工作完成。
        Framebuffer framebuffer = default;
        DescriptorSet descriptorSet = default;
        try
        {
            framebuffer = CreateExternalFramebuffer(rgbaView, width, height);
            descriptorSet = AllocateExternalDescriptorSet();
            RenderInto(cmd, nv12Source, planeViews, srcLayout, width, height, rgbaTarget, framebuffer, 0, descriptorSet);
            return framebuffer;
        }
        catch
        {
            if (descriptorSet.Handle != 0) ReleaseExternalDescriptorSet(descriptorSet);
            if (framebuffer.Handle != 0) ReleaseExternalFramebuffer(framebuffer);
            throw;
        }
    }

    /// <summary>
    /// 核心绘制：在同命令缓冲内把 NV12（两平面视图）经片元着色器转 RGBA 到指定目标，并置于 <see cref="ImageLayout.TransferSrcOptimal"/>。
    /// 源/目标布局转换均自调用方给定布局起算（RGBA 目标固定从 Undefined 起算）。
    /// </summary>
    private void RenderInto(CommandBuffer cmd, Image nv12Source, (ImageView Y, ImageView UV) planeViews, ImageLayout srcLayout, uint width, uint height, Image rgbaImage, Framebuffer framebuffer, uint baseArrayLayer, DescriptorSet? externalDescriptorSet = null)
    {
        // NV12 两平面 -> ShaderReadOnlyOptimal（供着色器采样；源已具备 SampledBit 用法）。
        // 源为硬解 DPB（交付布局 = VideoDecodeDpbKhr）：解码器对该图像的写入必须作为「可用性」操作被本屏障建立，
        // 否则着色器采样到的是解码写入前的零初始化内存（纯绿）。Silk.NET 2.23.0 的 video-decode 阶段/访问位
        // 仅存在于 PipelineStageFlags2/AccessFlags2（须 synchronization2），故用 AllCommandsBit + MemoryWriteBit
        // 的「全屏障」等价覆盖解码写入（与解码器 EnsureSlotDecodeLayout 的覆盖式屏障对称，规范合法）。
        TransitionImageLayout(cmd, nv12Source, srcLayout, ImageLayout.ShaderReadOnlyOptimal,
            AccessFlags.MemoryWriteBit, AccessFlags.ShaderReadBit,
            PipelineStageFlags.AllCommandsBit, PipelineStageFlags.FragmentShaderBit,
            ImageAspectFlags.Plane0BitKhr, baseArrayLayer);
        TransitionImageLayout(cmd, nv12Source, srcLayout, ImageLayout.ShaderReadOnlyOptimal,
            AccessFlags.MemoryWriteBit, AccessFlags.ShaderReadBit,
            PipelineStageFlags.AllCommandsBit, PipelineStageFlags.FragmentShaderBit,
            ImageAspectFlags.Plane1BitKhr, baseArrayLayer);

        // RGBA 目标 -> ColorAttachmentOptimal（render pass loadOp=Clear）
        TransitionImageLayout(cmd, rgbaImage, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal,
            AccessFlags.None, AccessFlags.ColorAttachmentWriteBit,
            PipelineStageFlags.TopOfPipeBit, PipelineStageFlags.ColorAttachmentOutputBit,
            ImageAspectFlags.ColorBit);

        UpdateDescriptorSet(planeViews, externalDescriptorSet ?? _descriptorSet);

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

        PushConstants pc = new();
        pc.SrcCrop[0] = 0f; pc.SrcCrop[1] = 0f; pc.SrcCrop[2] = 1f; pc.SrcCrop[3] = 1f;
        pc.Format = FormatNv12;
        pc.IsBgra = 0; // 逻辑 R/G/B/A，由 attachment 格式决定存储分量顺序
        pc.FlipY = 1;  // 与软件帧路径一致，避免画面上下颠倒
        pc.Pad = 0;
        VulkanNative.CmdPushConstants(cmd, _pipelineLayout,
            ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
            0, (uint)sizeof(PushConstants), &pc);

        var descriptorSet = externalDescriptorSet ?? _descriptorSet;
        VulkanNative.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout,
            0, 1, &descriptorSet, 0, null);
        VulkanNative.CmdDraw(cmd, 3, 1, 0, 0);
        VulkanNative.CmdEndRenderPass(cmd);

        // RGBA 目标 -> TransferSrcOptimal（供调用方 blit 到 SwapChain）
        TransitionImageLayout(cmd, rgbaImage, ImageLayout.ColorAttachmentOptimal, ImageLayout.TransferSrcOptimal,
            AccessFlags.ColorAttachmentWriteBit, AccessFlags.TransferReadBit,
            PipelineStageFlags.ColorAttachmentOutputBit, PipelineStageFlags.TransferBit,
            ImageAspectFlags.ColorBit);
    }

    /// <summary>
    /// 释放转换器持有的全部 GPU 资源（平面视图缓存 / 帧缓冲 / 管线与 RenderPass / 描述符 / 采样器 / 着色器模块 / 内部缓存的 RGBA 目标及其内存；幂等）。
    /// 不销毁借用的 VkDevice；调用方提供的 RGBA 目标（Convert 重载）不在释放范围。
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_device.Handle == 0) return;

        foreach (var kv in _planeViews)
        {
            if (kv.Value.Y.Handle != 0) VulkanNative.DestroyImageView(_device, kv.Value.Y, null);
            if (kv.Value.UV.Handle != 0) VulkanNative.DestroyImageView(_device, kv.Value.UV, null);
        }
        _planeViews.Clear();

        // YCbCr 整图采样路径资源（DPB 视图缓存 / 帧缓冲 / 内嵌转换器）。
        foreach (var kv in _dpbMultiPlaneViews)
            if (kv.Value.Handle != 0) VulkanNative.DestroyImageView(_device, kv.Value, null);
        _dpbMultiPlaneViews.Clear();
        ReleaseYcbcrRing();
        _ycbcrConverter?.Dispose();
        _ycbcrConverter = null;

        foreach (ulong handle in _externalFramebuffers)
            VulkanNative.DestroyFramebuffer(_device, new Framebuffer(handle), null);
        _externalFramebuffers.Clear();
        ReleaseFramebuffer();
        ReleasePipelineAndRenderPass();
        if (_pipelineLayout.Handle != 0) { VulkanNative.DestroyPipelineLayout(_device, _pipelineLayout, null); _pipelineLayout = default; }
        if (_descriptorPool.Handle != 0) { VulkanNative.DestroyDescriptorPool(_device, _descriptorPool, null); _descriptorPool = default; }
        if (_descriptorSetLayout.Handle != 0) { VulkanNative.DestroyDescriptorSetLayout(_device, _descriptorSetLayout, null); _descriptorSetLayout = default; }
        if (_sampler.Handle != 0) { VulkanNative.DestroySampler(_device, _sampler, null); _sampler = default; }
        if (_vertModule.Handle != 0) { VulkanNative.DestroyShaderModule(_device, _vertModule, null); _vertModule = default; }
        if (_fragModule.Handle != 0) { VulkanNative.DestroyShaderModule(_device, _fragModule, null); _fragModule = default; }

        ReleaseRgbaTarget();
    }

    /// <summary>为外部转换分配独立的描述符集，避免多帧在途时复写源视图。</summary>
    /// <returns>本槽专用描述符集。</returns>
    internal DescriptorSet AllocateExternalDescriptorSet()
    {
        EnsureDescriptorPoolAndSet();
        var layout = _descriptorSetLayout;
        var info = new DescriptorSetAllocateInfo
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _descriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = &layout,
        };
        if (VulkanNative.AllocateDescriptorSets(_device, &info, out DescriptorSet set) != Result.Success)
            throw new InvalidOperationException("vkAllocateDescriptorSets（NV12 外部转换槽）失败。");
        return set;
    }

    /// <summary>在转换完成后归还描述符集，避免长播放持续耗尽描述符池。</summary>
    internal void ReleaseExternalDescriptorSet(DescriptorSet descriptorSet)
    {
        if (descriptorSet.Handle == 0 || _descriptorPool.Handle == 0) return;
        Result result = VulkanNative.FreeDescriptorSets(_device, _descriptorPool, 1, &descriptorSet);
        if (result != Result.Success)
            throw new InvalidOperationException($"vkFreeDescriptorSets（NV12 转换槽）失败: {result}");
    }

    /// <summary>为外部转换创建 framebuffer，所有权随对应提交槽回收。</summary>
    /// <param name="view">目标图像视图。</param>
    /// <param name="width">目标宽度（像素）。</param>
    /// <param name="height">目标高度（像素）。</param>
    /// <returns>本槽专用 framebuffer。</returns>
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
            throw new InvalidOperationException("vkCreateFramebuffer（NV12 转换·外部 RGBA 目标）失败。");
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

    private void TransitionImageLayout(CommandBuffer cmd, Image image, ImageLayout oldLayout, ImageLayout newLayout,
        AccessFlags srcAccess, AccessFlags dstAccess, PipelineStageFlags srcStage, PipelineStageFlags dstStage, ImageAspectFlags aspect, uint baseArrayLayer = 0)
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

    private uint FindMemoryType(uint memoryTypeBits, MemoryPropertyFlags properties)
    {
        PhysicalDeviceMemoryProperties props;
        VulkanNative.GetPhysicalDeviceMemoryProperties(_physicalDevice, &props);
        for (uint i = 0; i < props.MemoryTypeCount; i++)
            if ((memoryTypeBits & (1u << (int)i)) != 0 && (props.MemoryTypes[(int)i].PropertyFlags & properties) == properties)
                return i;
        for (uint i = 0; i < props.MemoryTypeCount; i++)
            if ((memoryTypeBits & (1u << (int)i)) != 0) return i;
        throw new InvalidOperationException("未找到合适的 Vulkan 内存类型（NV12 转换）。");
    }
}
