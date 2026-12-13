using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Silk.NET.Vulkan;
using LingFan.Media.Abstractions;

namespace LingFan.Media.GPUShare.Vulkan;

// VulkanNv12ToRgbaConverter 的 Target 职责段（部分类，由 VulkanNv12ToRgbaConverter.cs 按职责拆分，编译期等价）。
// 字段与核心编排（ctor/Convert/RenderInto/Dispose）在主文件；GPU 转换零反射原生调用。
public sealed unsafe partial class VulkanNv12ToRgbaConverter
{
    /// <summary>
    /// 为 NV12 源图像创建 Y/UV 平面视图（采样用）。调用方在命令提交完成后须经 <see cref="DestroyPlaneViews"/> 销毁，
    /// 避免与内部 <c>_planeViews</c> 缓存（仅服务长生命周期 DPB）冲突——导入纹理为瞬态，句柄值可能被复用导致陈旧条目。
    /// </summary>
    /// <param name="nv12Source">8-bit NV12 源图像。</param>
    public (ImageView Y, ImageView UV) CreatePlaneViews(Image nv12Source)
        => CreatePlaneViews(nv12Source, tenBit: false);

    /// <summary>
    /// 为双平面 YUV 源图像创建按位深匹配的 Y/UV 平面视图（采样用）；销毁责任同 <see cref="CreatePlaneViews(Image)"/>。
    /// </summary>
    /// <param name="source">双平面源图像（8-bit NV12 或 10-bit P010）。</param>
    /// <param name="tenBit">源为 10-bit（P010）时为 <see langword="true"/>，平面视图取 R16 / R16G16。</param>
    public (ImageView Y, ImageView UV) CreatePlaneViews(Image source, bool tenBit)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return tenBit
            ? (CreatePlaneView(source, ImageAspectFlags.Plane0BitKhr, Format.R16Unorm, 0),
               CreatePlaneView(source, ImageAspectFlags.Plane1BitKhr, Format.R16G16Unorm, 0))
            : (CreatePlaneView(source, ImageAspectFlags.Plane0BitKhr, Format.R8Unorm, 0),
               CreatePlaneView(source, ImageAspectFlags.Plane1BitKhr, Format.R8G8Unorm, 0));
    }

    /// <summary>销毁经 <see cref="CreatePlaneViews(Image, bool)"/> 创建的平面视图（须于命令提交完成后调用）。</summary>
    public void DestroyPlaneViews((ImageView Y, ImageView UV) pv)
    {
        if (_device.Handle == 0) return;
        if (pv.Y.Handle != 0) VulkanNative.DestroyImageView(_device, pv.Y, null);
        if (pv.UV.Handle != 0) VulkanNative.DestroyImageView(_device, pv.UV, null);
    }

    private void EnsureRgbaTarget(uint width, uint height, Format format)
    {
        if (_rgbaImage.Handle != 0 && _rgbaW == width && _rgbaH == height && _rgbaFormat == format) return;

        ReleaseFramebuffer();
        ReleaseRgbaTarget();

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
        if (VulkanNative.CreateImage(_device, &imageInfo, null, out _rgbaImage) != Result.Success)
            throw new InvalidOperationException("vkCreateImage（NV12 转换 RGBA 目标）失败。");

        MemoryRequirements memReq;
        VulkanNative.GetImageMemoryRequirements(_device, _rgbaImage, &memReq);
        uint memType = FindMemoryType(memReq.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit);
        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReq.Size,
            MemoryTypeIndex = memType,
        };
        if (VulkanNative.AllocateMemory(_device, &allocInfo, null, out _rgbaMemory) != Result.Success)
            throw new InvalidOperationException("vkAllocateMemory（NV12 转换 RGBA 目标）失败。");
        if (VulkanNative.BindImageMemory(_device, _rgbaImage, _rgbaMemory, 0) != Result.Success)
            throw new InvalidOperationException("vkBindImageMemory（NV12 转换 RGBA 目标）失败。");

        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = _rgbaImage,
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
        if (VulkanNative.CreateImageView(_device, &viewInfo, null, out _rgbaView) != Result.Success)
            throw new InvalidOperationException("vkCreateImageView（NV12 转换 RGBA 目标）失败。");

        _rgbaW = width; _rgbaH = height; _rgbaFormat = format;
    }

    private void EnsureFramebuffer()
    {
        if (_framebuffer.Handle != 0) return;
        if (_renderPass.Handle == 0 || _rgbaView.Handle == 0) return;
        var view = _rgbaView;
        FramebufferCreateInfo fbInfo = new()
        {
            SType = StructureType.FramebufferCreateInfo,
            RenderPass = _renderPass,
            AttachmentCount = 1,
            PAttachments = &view,
            Width = _rgbaW,
            Height = _rgbaH,
            Layers = 1,
        };
        if (VulkanNative.CreateFramebuffer(_device, &fbInfo, null, out _framebuffer) != Result.Success)
            throw new InvalidOperationException("vkCreateFramebuffer（NV12 转换）失败。");
    }

    private void EnsurePlaneViews(Image nv12Source, uint baseArrayLayer)
    {
        var key = (nv12Source.Handle, baseArrayLayer);
        if (_planeViews.ContainsKey(key)) return;
        ImageView yView = CreatePlaneView(nv12Source, ImageAspectFlags.Plane0BitKhr, Format.R8Unorm, baseArrayLayer);
        ImageView uvView = CreatePlaneView(nv12Source, ImageAspectFlags.Plane1BitKhr, Format.R8G8Unorm, baseArrayLayer);
        _planeViews[key] = (yView, uvView);
    }

    private ImageView CreatePlaneView(Image img, ImageAspectFlags aspect, Format format, uint baseArrayLayer)
    {
        // per-plane 视图（R8/R8G8）须链 VkImageViewUsageCreateInfo、usage=Sampled（子集），
        // 避免继承图像的多 planar 用法触发 VUID-08333/08335；图像已带 MUTABLE_FORMAT_BIT（VUID-12397/01564）。
        ImageViewUsageCreateInfo viewUsage;
        viewUsage.SType = StructureType.ImageViewUsageCreateInfo;
        viewUsage.PNext = null;
        viewUsage.Usage = ImageUsageFlags.SampledBit;
        ImageViewCreateInfo vi = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = img,
            ViewType = ImageViewType.Type2D,
            Format = format,
            SubresourceRange = new ImageSubresourceRange
            {
                AspectMask = aspect,
                BaseMipLevel = 0,
                LevelCount = 1,
                BaseArrayLayer = baseArrayLayer,
                LayerCount = 1,
            },
            PNext = &viewUsage,
        };
        ImageView view;
        if (VulkanNative.CreateImageView(_device, &vi, null, out view) != Result.Success)
            throw new InvalidOperationException("vkCreateImageView（NV12 平面视图）失败。");
        return view;
    }

    private void ReleaseFramebuffer()
    {
        if (_device.Handle == 0) return;
        if (_framebuffer.Handle != 0) { VulkanNative.DestroyFramebuffer(_device, _framebuffer, null); _framebuffer = default; }
    }

    private void ReleaseRgbaTarget()
    {
        if (_device.Handle == 0) return;
        if (_rgbaView.Handle != 0) { VulkanNative.DestroyImageView(_device, _rgbaView, null); _rgbaView = default; }
        if (_rgbaImage.Handle != 0) { VulkanNative.DestroyImage(_device, _rgbaImage, null); _rgbaImage = default; }
        if (_rgbaMemory.Handle != 0) { VulkanNative.FreeMemory(_device, _rgbaMemory, null); _rgbaMemory = default; }
        _rgbaW = 0; _rgbaH = 0; _rgbaFormat = (Format)0;
    }

    // YCbCr 整图采样路径（硬解 DPB 专用，无需 MUTABLE_FORMAT）
    // 部分驱动视频格式支持集 flags=0（不含 MUTABLE），per-plane R8/R8G8 视图不可建；
    // 改经整图多平面视图 + YCbCr 采样器一次 texture() 取回转换后 RGB（ycbcr.frag）。
    // 复用 VulkanYcbcrToRgbaConverter 的转换/管线机制，本类仅持有其实例与 DPB 视图缓存。

    private VulkanYcbcrToRgbaConverter? _ycbcrConverter;
    private readonly Dictionary<(ulong ImageHandle, uint Layer), ImageView> _dpbMultiPlaneViews = new();

    // 帧环隔离：渲染器多帧在途（命令缓冲/围栏按槽轮换）时，单份 RGBA 目标 / 帧缓冲 / 描述符集会被
    // 后一帧在前一帧 GPU 绘制尚未执行时改写（写后写 / 描述符改写均非规范）。按调用方帧环槽各持一套。
    private sealed class YcbcrRingSlot
    {
        public Image RgbaImage;
        public DeviceMemory RgbaMemory;
        public ImageView RgbaView;
        public uint W, H;
        public Format Format;
        public Framebuffer Framebuffer;
        public DescriptorSet DescriptorSet;
        // 描述符当前绑定的 (DPB 图像, 层)：DPB 视图按层缓存且稳定，仅层变更时才需改写描述符。
        public ulong DsImageHandle;
        public uint DsLayer;
        public bool DsValid;
    }
    private readonly System.Collections.Generic.List<YcbcrRingSlot> _ycbcrRing = new();

    /// <summary>
    /// 把硬解 DPB 的 NV12 图像经 YCbCr 整图采样转 RGBA（内部缓存目标，转后 TransferSrcOptimal）。
    /// 与 <see cref="Convert(CommandBuffer, Image, ImageLayout, uint, uint, uint, Format, out Image)"/>
    /// 的区别：不建 per-plane 视图、不要求源图像带 MUTABLE_FORMAT。
    /// </summary>
    /// <param name="cmd">正在记录的命令缓冲。</param>
    /// <param name="nv12Source">NV12 DPB 图像。</param>
    /// <param name="srcLayout">源交付布局（VideoDecodeDpbKhr）。</param>
    /// <param name="baseArrayLayer">DPB 槽数组层。</param>
    /// <param name="width">宽度（像素）。</param>
    /// <param name="height">高度（像素）。</param>
    /// <param name="targetFormat">RGBA 目标格式（与 SwapChain 一致）。</param>
    /// <param name="ringIndex">调用方帧环槽序号（目标/帧缓冲/描述符按槽隔离，多帧在途互不覆写）。</param>
    /// <param name="uvScaleX">源采样横向跨度（归一化；1=全宽，UniformToFill 传 cover 裁剪比例）。</param>
    /// <param name="uvScaleY">源采样纵向跨度（归一化；1=全高）。</param>
    /// <param name="uvOffsetX">源采样横向起点（归一化，纹理坐标左下原点）。</param>
    /// <param name="uvOffsetY">源采样纵向起点（归一化，纹理坐标左下原点）。</param>
    /// <param name="rgbaTarget">转出的 RGBA VkImage（TransferSrcOptimal）。</param>
    /// <remarks>
    /// <para><paramref name="width"/>/<paramref name="height"/> 为<b>输出</b>尺寸：整图 YCbCr 采样在片元阶段按输出分辨率
    /// 取样，源为硬解 DPB 时不经 CPU 亦无全尺寸中转；输出尺寸小于源即等效于渲染期缩放（GPU 负载随输出
    /// 像素数而非源像素数）。调用方按 ScaleMode 给出目标矩形尺寸，再 blit 到 SwapChain 对应矩形。</para>
    /// <para>RGBA 目标首帧以 <see cref="ImageLayout.Undefined"/> 创建，每次绘制 loadOp=Clear 后转 TransferSrcOptimal；
    /// 下一帧复用时回退路径由 RenderPass 的 Undefined 起始布局声明覆盖，无需显式屏障回转。</para>
    /// </remarks>
    public void ConvertViaYcbcr(CommandBuffer cmd, Image nv12Source, ImageLayout srcLayout, uint baseArrayLayer,
        uint width, uint height, Format targetFormat, int ringIndex, out Image rgbaTarget,
        float uvScaleX = 1f, float uvScaleY = 1f, float uvOffsetX = 0f, float uvOffsetY = 0f)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _ycbcrConverter ??= new VulkanYcbcrToRgbaConverter(_device, _physicalDevice, _logger);
        // BT.601 全范围（与 yuv.frag NV12 数学同口径；色彩元数据驱动的模型选择当前不支持）。
        _ycbcrConverter.EnsurePipelineForFormat(targetFormat, Format.G8B8R82Plane420Unorm,
            SamplerYcbcrModelConversion.Ycbcr601, SamplerYcbcrRange.Full);
        if (ringIndex < 0) throw new ArgumentOutOfRangeException(nameof(ringIndex));
        while (_ycbcrRing.Count <= ringIndex)
        {
            var empty = new YcbcrRingSlot { Format = (Format)0 };
            empty.DescriptorSet = _ycbcrConverter.AllocateDescriptorSet();
            _ycbcrRing.Add(empty);
        }
        YcbcrRingSlot slot = _ycbcrRing[ringIndex];
        if (slot.RgbaImage.Handle == 0 || slot.W != width || slot.H != height || slot.Format != targetFormat)
        {
            ReleaseYcbcrRingSlot(slot);
            CreateYcbcrRingSlot(slot, width, height, targetFormat);
        }

        var key = (nv12Source.Handle, baseArrayLayer);
        if (!_dpbMultiPlaneViews.TryGetValue(key, out var view))
        {
            view = _ycbcrConverter.CreateMultiPlaneView(nv12Source, Format.G8B8R82Plane420Unorm, baseArrayLayer);
            _dpbMultiPlaneViews[key] = view;
        }

        // 描述符仅在本槽上次绑定的是别的 DPB 层时改写（DPB 视图稳定，层号即身份）。
        if (!slot.DsValid || slot.DsImageHandle != nv12Source.Handle || slot.DsLayer != baseArrayLayer)
        {
            _ycbcrConverter.UpdateDescriptorSet(slot.DescriptorSet, view);
            slot.DsImageHandle = nv12Source.Handle; slot.DsLayer = baseArrayLayer; slot.DsValid = true;
        }

        _ycbcrConverter.ConvertMultiPlane(cmd, nv12Source, view, srcLayout, baseArrayLayer,
            width, height, slot.RgbaImage, slot.Framebuffer, slot.DescriptorSet,
            uvScaleX, uvScaleY, uvOffsetX, uvOffsetY);
        rgbaTarget = slot.RgbaImage;
    }

    /// <summary>按输出尺寸/格式建本槽的 RGBA 目标与帧缓冲（描述符集沿用槽已分配的那枚）。</summary>
    private void CreateYcbcrRingSlot(YcbcrRingSlot slot, uint width, uint height, Format format)
    {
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
        if (VulkanNative.CreateImage(_device, &imageInfo, null, out slot.RgbaImage) != Result.Success)
            throw new InvalidOperationException("vkCreateImage（YCbCr 转换 RGBA 目标）失败。");
        MemoryRequirements memReq;
        VulkanNative.GetImageMemoryRequirements(_device, slot.RgbaImage, &memReq);
        uint memType = FindMemoryType(memReq.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit);
        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReq.Size,
            MemoryTypeIndex = memType,
        };
        if (VulkanNative.AllocateMemory(_device, &allocInfo, null, out slot.RgbaMemory) != Result.Success)
            throw new InvalidOperationException("vkAllocateMemory（YCbCr 转换 RGBA 目标）失败。");
        if (VulkanNative.BindImageMemory(_device, slot.RgbaImage, slot.RgbaMemory, 0) != Result.Success)
            throw new InvalidOperationException("vkBindImageMemory（YCbCr 转换 RGBA 目标）失败。");
        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = slot.RgbaImage,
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
        if (VulkanNative.CreateImageView(_device, &viewInfo, null, out slot.RgbaView) != Result.Success)
            throw new InvalidOperationException("vkCreateImageView（YCbCr 转换 RGBA 目标）失败。");
        var view = slot.RgbaView;
        FramebufferCreateInfo fbInfo = new()
        {
            SType = StructureType.FramebufferCreateInfo,
            RenderPass = _ycbcrConverter!.RenderPassForFramebuffer,
            AttachmentCount = 1,
            PAttachments = &view,
            Width = width,
            Height = height,
            Layers = 1,
        };
        if (VulkanNative.CreateFramebuffer(_device, &fbInfo, null, out slot.Framebuffer) != Result.Success)
            throw new InvalidOperationException("vkCreateFramebuffer（YCbCr DPB 转换）失败。");
        slot.W = width; slot.H = height; slot.Format = format;
    }

    /// <summary>释放本槽的 RGBA 目标与帧缓冲（描述符集随转换器描述符池释放，不单独回收）。</summary>
    private void ReleaseYcbcrRingSlot(YcbcrRingSlot slot)
    {
        if (slot.Framebuffer.Handle != 0) { VulkanNative.DestroyFramebuffer(_device, slot.Framebuffer, null); slot.Framebuffer = default; }
        if (slot.RgbaView.Handle != 0) { VulkanNative.DestroyImageView(_device, slot.RgbaView, null); slot.RgbaView = default; }
        if (slot.RgbaImage.Handle != 0) { VulkanNative.DestroyImage(_device, slot.RgbaImage, null); slot.RgbaImage = default; }
        if (slot.RgbaMemory.Handle != 0) { VulkanNative.FreeMemory(_device, slot.RgbaMemory, null); slot.RgbaMemory = default; }
        slot.W = 0; slot.H = 0; slot.Format = (Format)0; slot.DsValid = false;
    }

    /// <summary>释放全部帧环槽的 RGBA 目标与帧缓冲（Dispose 路径）。</summary>
    private void ReleaseYcbcrRing()
    {
        foreach (var slot in _ycbcrRing) ReleaseYcbcrRingSlot(slot);
        _ycbcrRing.Clear();
    }
}
