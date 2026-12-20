using System;
using System.Runtime.InteropServices;

namespace LingFan.Media.Renderers.Vulkan;

// VulkanGpuFrameProducer 的 NV12 导入转换职责段（部分类，按职责拆分，编译期等价）。
// NV12 双平面导入与 RGBA 目标创建/转换；Win32/Linux 句柄导入在 Import 主段。
public sealed unsafe partial class VulkanGpuFrameProducer
{
    /// <summary>
    /// NV12 外部纹理零拷贝导入：把解码后端输出的 NV12 原生句柄（Windows D3D11 共享 / Linux VAAPI dma_buf）
    /// 经 Vulkan 外部内存导入为 NV12 VkImage，再用中性 <see cref="VulkanNv12ToRgbaConverter"/> 在 GPU 内转 RGBA，
    /// 交付 RGBA <see cref="VulkanImageResource"/> 供渲染器 blit 上屏（零 CPU 回读）。
    /// </summary>
    /// <remarks>
    /// <para>RGBA 目标由本方法创建并所有权转移给调用方（经 <see cref="VulkanImageResource"/> 释放）；
    /// NV12 外部图像转码后即销毁并关闭原生句柄（单一责任人）；寿命钉扎所有者（解码侧克隆帧）
    /// 在转换完成、源图像销毁后即归还——RGBA 产物独立于源内存，无需钉扎到纹理寿命。
    /// 转换器/命令池/图形队列惰性创建，随 <see cref="Dispose"/> 释放。</para>
    /// <para>句柄所有权契约（单一责任人）：无论成功/失败，本方法在返回前关闭原生句柄（NT HANDLE / fd），防内核泄漏。</para>
    /// </remarks>
    private unsafe bool TryImportNv12(GpuFrameImportSource source, out IGpuTextureResource? texture)
    {
        texture = null;

        bool isWindows = OperatingSystem.IsWindows();
        ExternalMemoryHandleTypeFlags handleType = isWindows
            ? ExternalMemoryHandleTypeFlags.D3D11TextureBit
            : ExternalMemoryHandleTypeFlags.DmaBufBitExt;

        // 1) 建双平面外部 VkImage（NV12 为 G8B8R82Plane420Unorm、P010 为 10-bit 双平面格式；仅采样用法）。
        //    逐平面视图用与位深匹配的格式（8-bit R8/R8G8、10-bit R16/R16G16），故图像须带 MUTABLE_FORMAT。
        bool tenBit = source.Format == PixelFormat.P010;
        Format sourceFormat = tenBit
            ? Format.G10X6B10X6R10X62Plane420Unorm3Pack16
            : Format.G8B8R82Plane420Unorm;
        var extMem = new ExternalMemoryImageCreateInfo
        {
            SType = StructureType.ExternalMemoryImageCreateInfo,
            HandleTypes = handleType,
        };
        var ci = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = sourceFormat,
            Flags = ImageCreateFlags.CreateMutableFormatBit,
            Extent = new Extent3D((uint)source.Width, (uint)source.Height, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.SampledBit,
            SharingMode = SharingMode.Exclusive,
            InitialLayout = ImageLayout.Undefined,
        };
        ExternalMemoryImageCreateInfo* pExt = &extMem;
        ci.PNext = pExt;

        Image nv12Image;
        if (VulkanNative.CreateImage(_device, &ci, null, out nv12Image) != Result.Success)
        {
            CloseHandleIfNeeded(source, isWindows);
            return false;
        }

        DeviceMemory nv12Memory = default;
        (ImageView Y, ImageView UV) planeViews = default;
        Image rgbaImage = default;
        DeviceMemory rgbaMemory = default;
        ImageView rgbaView = default;
        bool imported = false, rgbaBuilt = false;

        try
        {
            var req = QueryImageMemoryRequirements(nv12Image);

            if (isWindows)
            {
                var imp = new ImportMemoryWin32HandleInfoKHR
                {
                    SType = StructureType.ImportMemoryWin32HandleInfoKhr,
                    HandleType = handleType,
                    Handle = source.Handle,
                };
                var ai = new MemoryAllocateInfo
                {
                    SType = StructureType.MemoryAllocateInfo,
                    PNext = &imp,
                    AllocationSize = req.Size,
                    MemoryTypeIndex = ExternalCompatibleMemoryType(req.MemoryTypeBits),
                };
                if (VulkanNative.AllocateMemory(_device, &ai, null, out nv12Memory) != Result.Success)
                {
                    CloseHandle(source.Handle);
                    return false;
                }
            }
            else
            {
                var imp = new ImportMemoryFdInfoKHR
                {
                    SType = StructureType.ImportMemoryFDInfoKhr,
                    HandleType = handleType,
                    Fd = (int)source.Handle,
                };
                var ai = new MemoryAllocateInfo
                {
                    SType = StructureType.MemoryAllocateInfo,
                    PNext = (void*)&imp,
                    AllocationSize = req.Size,
                    MemoryTypeIndex = ExternalCompatibleMemoryType(req.MemoryTypeBits),
                };
                if (VulkanNative.AllocateMemory(_device, &ai, null, out nv12Memory) != Result.Success)
                {
                    VulkanNative.DestroyImage(_device, nv12Image, null);
                    CloseHandleIfNeeded(source, isWindows); // 失败出口：fd/句柄未导入，须关闭防泄漏
                    return false;
                }
            }
            imported = true;

            if (VulkanNative.BindImageMemory(_device, nv12Image, nv12Memory, 0) != Result.Success)
            {
                VulkanNative.FreeMemory(_device, nv12Memory, null);
                if (isWindows) CloseHandleIfNeeded(source, isWindows);
                return false;
            }

            // 2) 建 RGBA 目标（内部 Vulkan 图像，交付给调用方拥有）
            Format rgbaFormat = Format.B8G8R8A8Unorm;
            if (!TryCreateRgbaTarget((uint)source.Width, (uint)source.Height, rgbaFormat, out rgbaImage, out rgbaMemory, out rgbaView))
            {
                VulkanNative.DestroyImage(_device, nv12Image, null);
                VulkanNative.FreeMemory(_device, nv12Memory, null);
                if (isWindows) CloseHandleIfNeeded(source, isWindows);
                return false;
            }
            rgbaBuilt = true;

            // 3) 记录转换命令 + 提交 + 等待（NV12 平面视图须存活至提交完成）
            //    提交段持 _queueGate：与 AHB 转换/回读路径共用图形队列，VkQueue 须宿主同步。
            lock (_queueGate)
            {
                if (!EnsureConvertResources() ||
                    !TryConvertNv12(nv12Image, ref planeViews, rgbaImage, rgbaView, (uint)source.Width, (uint)source.Height, rgbaFormat, tenBit))
                {
                    if (planeViews.Y.Handle != 0 || planeViews.UV.Handle != 0) _converter?.DestroyPlaneViews(planeViews);
                    ReleaseRgbaTarget(rgbaImage, rgbaMemory, rgbaView);
                    rgbaBuilt = false;
                    VulkanNative.DestroyImage(_device, nv12Image, null);
                    VulkanNative.FreeMemory(_device, nv12Memory, null);
                    if (isWindows) CloseHandleIfNeeded(source, isWindows);
                    return false;
                }
            }

            // 4) 清理 NV12 外部图像（转码已完成，RGBA 已独立）并关闭原生句柄（单一责任人）
            _converter!.DestroyPlaneViews(planeViews);
            VulkanNative.DestroyImage(_device, nv12Image, null);
            VulkanNative.FreeMemory(_device, nv12Memory, null);
            if (isWindows) CloseHandleIfNeeded(source, isWindows);
            // 钉扎的克隆帧此刻归还：Vulkan 已不再引用源内存，VA surface 可回池。
            // 失败出口的归还由 TryImport 分派统一负责（SafeHandle 释放幂等）。
            source.LifetimeOwner?.Dispose();

            // 5) 交付 RGBA 资源（所有权转移给调用方；当前处 TransferSrcOptimal，供渲染器 blit）
            texture = new VulkanImageResource(_device, rgbaImage, rgbaMemory,
                source.Width, source.Height, PixelFormat.BGRA32, 0, ImageLayout.TransferSrcOptimal,
                readback: r => ReadbackRgbaToCpu(r));
            return true;
        }
        catch
        {
            if (planeViews.Y.Handle != 0 || planeViews.UV.Handle != 0) _converter?.DestroyPlaneViews(planeViews);
            if (rgbaBuilt) ReleaseRgbaTarget(rgbaImage, rgbaMemory, rgbaView);
            if (imported) VulkanNative.FreeMemory(_device, nv12Memory, null);
            VulkanNative.DestroyImage(_device, nv12Image, null);
            if (isWindows || !imported) CloseHandleIfNeeded(source, isWindows);
            throw;
        }
    }
}
