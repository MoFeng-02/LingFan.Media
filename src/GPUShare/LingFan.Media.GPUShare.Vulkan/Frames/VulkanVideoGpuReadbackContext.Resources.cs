using System;
using Silk.NET.Vulkan;

namespace LingFan.Media.GPUShare.Vulkan;

// VulkanVideoGpuReadbackContext 的资源管理职责段（部分类）：LINEAR 中转图与
// host-visible staging 缓冲的创建/扩容/释放。LINEAR 布局 rowPitch 由
// vkGetImageSubresourceLayout 权威报告，copy-to-buffer 按其线性化无 tiling 歧义。
public sealed unsafe partial class VulkanVideoGpuReadbackContext
{
        /// <summary>
    /// 创建/复用 LINEAR tiling NV12 中转图（官方回读口径）。LINEAR 布局的 rowPitch 由
    /// vkGetImageSubresourceLayout 权威报告，copy-to-buffer 按其线性化无 tiling 歧义。
    /// </summary>
    private void EnsureLinearImage(uint w, uint h)
    {
        if (_linearImage.Handle != 0 && _linearW == w && _linearH == h) return;
        ReleaseLinearImage();

        var ci = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = Format.G8B8R82Plane420Unorm,
            Extent = new Extent3D(w, h, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Linear,
            Usage = ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit,
            SharingMode = SharingMode.Exclusive,
            InitialLayout = ImageLayout.Undefined,
        };
        if (VulkanNative.CreateImage(_device, ref ci, null, out _linearImage) != Result.Success)
            throw new InvalidOperationException("readback: 创建 LINEAR 中转图失败");
        MemoryRequirements req;
        VulkanNative.GetImageMemoryRequirements(_device, _linearImage, &req);
        uint memType = FindMemoryType(req.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit);
        var alloc = new MemoryAllocateInfo { SType = StructureType.MemoryAllocateInfo, AllocationSize = req.Size, MemoryTypeIndex = memType };
        if (VulkanNative.AllocateMemory(_device, ref alloc, null, out _linearMemory) != Result.Success)
            throw new InvalidOperationException("readback: 分配 LINEAR 中转图内存失败");
        VulkanNative.BindImageMemory(_device, _linearImage, _linearMemory, 0);

        ImageSubresource ySub = new() { AspectMask = ImageAspectFlags.Plane0BitKhr, MipLevel = 0, ArrayLayer = 0 };
        ImageSubresource uvSub = new() { AspectMask = ImageAspectFlags.Plane1BitKhr, MipLevel = 0, ArrayLayer = 0 };
        SubresourceLayout yL, uvL;
        VulkanNative.GetImageSubresourceLayout(_device, _linearImage, &ySub, &yL);
        VulkanNative.GetImageSubresourceLayout(_device, _linearImage, &uvSub, &uvL);
        _linearYPitch = (uint)yL.RowPitch;
        _linearUvPitch = (uint)uvL.RowPitch;
        _linearUvOffset = uvL.Offset;
        _linearW = w; _linearH = h;
    }

    private void ReleaseLinearImage()
    {
        if (_device.Handle == 0) return;
        if (_linearImage.Handle != 0) { VulkanNative.DestroyImage(_device, _linearImage, null); _linearImage = default; }
        if (_linearMemory.Handle != 0) { VulkanNative.FreeMemory(_device, _linearMemory, null); _linearMemory = default; }
        _linearW = 0; _linearH = 0;
    }

    private void EnsureStaging(uint w, uint h, uint yPitch, uint uvPitch)
    {
        // NV12 = Y(rowPitch×H) + UV(uvPitch×H/2) + 平面间对齐填充；以 LINEAR 布局 plane1 offset+size 为准。
        ulong required = _linearUvOffset + (ulong)uvPitch * (h / 2);
        if (required < 4096) required = 4096;
        if (_stagingBuffer.Handle != 0 && _stagingW == w && _stagingH == h && _stagingSize >= required) return;

        ReleaseStaging();
        _stagingSize = required;

        var bufCi = new BufferCreateInfo
        {
            SType = StructureType.BufferCreateInfo,
            Size = _stagingSize,
            Usage = BufferUsageFlags.TransferDstBit,
            SharingMode = SharingMode.Exclusive,
        };
        if (VulkanNative.CreateBuffer(_device, ref bufCi, null, out _stagingBuffer) != Result.Success)
            throw new InvalidOperationException("readback: 创建 staging 缓冲失败");

        MemoryRequirements memReq;
        VulkanNative.GetBufferMemoryRequirements(_device, _stagingBuffer, &memReq);
        uint memType = FindMemoryType(memReq.MemoryTypeBits,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        var alloc = new MemoryAllocateInfo
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReq.Size,
            MemoryTypeIndex = memType,
        };
        if (VulkanNative.AllocateMemory(_device, ref alloc, null, out _stagingMemory) != Result.Success)
            throw new InvalidOperationException("readback: 分配 staging 内存失败");
        if (VulkanNative.BindBufferMemory(_device, _stagingBuffer, _stagingMemory, 0) != Result.Success)
            throw new InvalidOperationException("readback: 绑定 staging 内存失败");

        void* mapped = null;
        if (VulkanNative.MapMemory(_device, _stagingMemory, 0, _stagingSize, 0, &mapped) != Result.Success)
            throw new InvalidOperationException("readback: 映射 staging 内存失败");
        _stagingMapped = mapped;
        _stagingW = w;
        _stagingH = h;
    }

    private void ReleaseStaging()
    {
        if (_device.Handle == 0) return;
        if (_stagingMapped != null) { VulkanNative.UnmapMemory(_device, _stagingMemory); _stagingMapped = null; }
        if (_stagingBuffer.Handle != 0) { VulkanNative.DestroyBuffer(_device, _stagingBuffer, null); _stagingBuffer = default; }
        if (_stagingMemory.Handle != 0) { VulkanNative.FreeMemory(_device, _stagingMemory, null); _stagingMemory = default; }
        _stagingSize = 0; _stagingW = 0; _stagingH = 0;
    }

    private uint FindMemoryType(uint memoryTypeBits, MemoryPropertyFlags required)
    {
        PhysicalDeviceMemoryProperties props;
        VulkanNative.GetPhysicalDeviceMemoryProperties(_physicalDevice, &props);
        for (uint i = 0; i < props.MemoryTypeCount; i++)
            if ((memoryTypeBits & (1u << (int)i)) != 0 && (props.MemoryTypes[(int)i].PropertyFlags & required) == required)
                return i;
        for (uint i = 0; i < props.MemoryTypeCount; i++)
            if ((memoryTypeBits & (1u << (int)i)) != 0) return i;
        throw new InvalidOperationException("readback: 未找到 host-visible coherent 内存类型。");
    }
}
