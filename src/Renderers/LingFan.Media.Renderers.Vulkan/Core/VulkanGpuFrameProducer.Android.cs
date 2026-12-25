using System;
using System.Runtime.InteropServices;

namespace LingFan.Media.Renderers.Vulkan;

// VulkanGpuFrameProducer 的 Android 职责段（部分类，由 VulkanGpuFrameProducer.cs 按职责拆分，编译期等价）。
// 字段与核心编排（ctor/TryImport 分派/Dispose）在主文件；导入/转换/回读各路径零反射原生调用。
public sealed unsafe partial class VulkanGpuFrameProducer
{
    /// <summary>
    /// Android AHardwareBuffer 零拷贝导入：普通 RGBA AHB 直接导入并交给交换链；
    /// YUV 外部格式经 <see cref="VulkanYcbcrToRgbaConverter"/> 在 GPU 内转 RGBA 后上屏。
    /// 两条路径均不进行 CPU 像素转换。
    /// </summary>
    /// <remarks>
    /// <para><b>句柄所有权契约（与 Win32/fd 路径不同）</b>：AHB 指针由解码器<b>借用</b>给本方法——
    /// 导入为 dedicated VkDeviceMemory 后资源引用已由 Vulkan 持有；调用方提供的 LifetimeOwner
    /// 在对应导入工作完成或纹理释放时归还，覆盖 GPU 在途读取周期。</para>
    /// <para><b>导入失败</b>（扩展缺失 / externalFormat 无效 / 内存导入被拒）返回 <see langword="false"/>，
    /// 调用方回落软解，不虚报「已就绪」。</para>
    /// </remarks>
    private unsafe bool TryImportAndroidAHardwareBuffer(GpuFrameImportSource source, out IGpuTextureResource? texture)
    {
        texture = null;

        // 扩展/函数指针自检（设备未启用 AHB 扩展或 YCbCr 转换不可用 -> 诚实回落）。
        if (!VulkanNative.HasAndroidHardwareBufferProperties || !VulkanNative.HasSamplerYcbcrConversion)
        {
            if (_diagRemain > 0)
            {
                _diagRemain--;
                _logger?.LogWarning("[VKFDIAG] AHB 导入不可用：AHB 扩展或 samplerYcbcrConversion 函数未解析（设备未启用）");
            }
            return false;
        }

        // 首帧进入日志：标记导入已通过能力预检、即将进入 vkGetAndroidHardwareBufferPropertiesANDROID（仅打印一次，供阶段定位）。
        if (!_ahbEntryLogged)
        {
            _ahbEntryLogged = true;
            _logger?.LogInformation("[VKFDIAG] [AHB-TRACE] 首帧进入 TryImportAndroidAHardwareBuffer：ahb=0x{Ahb:X} {W}x{H}，即将 vkGetAndroidHardwareBufferPropertiesANDROID",
                source.Handle, source.Width, source.Height);
        }

        // 1) 查询 AHB 属性：内存（allocationSize/memoryTypeBits，AHB 导入的权威值）+ 格式（externalFormat/转换建议值）。
        AndroidHardwareBufferFormatPropertiesANDROID formatProps = new()
        {
            SType = StructureType.AndroidHardwareBufferFormatPropertiesAndroid,
        };
        AndroidHardwareBufferPropertiesANDROID props = new()
        {
            SType = StructureType.AndroidHardwareBufferPropertiesAndroid,
            PNext = &formatProps,
        };
        if (VulkanNative.GetAndroidHardwareBufferPropertiesANDROID(_device, source.Handle, &props) != Result.Success)
        {
            if (_diagRemain > 0) { _diagRemain--; _logger?.LogWarning("[VKFDIAG] vkGetAndroidHardwareBufferPropertiesANDROID 失败"); }
            return false;
        }
        bool concreteRgba = formatProps.Format == Format.R8G8B8A8Unorm;
        if (!concreteRgba && formatProps.ExternalFormat == 0)
        {
            if (_diagRemain > 0)
            {
                _diagRemain--;
                _logger?.LogWarning("[VKFDIAG] AHB 既非受支持的 RGBA 格式，也没有可用于 YCbCr 采样的外部格式。");
            }
            return false;
        }

        // 2) 创建外部格式 VkImage：UNDEFINED + AHB 句柄类型 + externalFormat；外部格式图像仅允许 SAMPLED 用法。
        var extFormat = new ExternalFormatANDROID
        {
            SType = StructureType.ExternalFormatAndroid,
            ExternalFormat = formatProps.ExternalFormat,
        };
        var extMem = new ExternalMemoryImageCreateInfo
        {
            SType = StructureType.ExternalMemoryImageCreateInfo,
            HandleTypes = ExternalMemoryHandleTypeFlags.AndroidHardwareBufferBitAndroid,
            PNext = concreteRgba ? null : &extFormat,
        };
        var ci = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = concreteRgba ? Format.R8G8B8A8Unorm : Format.Undefined,
            Extent = new Extent3D((uint)source.Width, (uint)source.Height, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit,
            SharingMode = SharingMode.Exclusive,
            InitialLayout = ImageLayout.Undefined,
            PNext = &extMem,
        };

        Image image;
        if (VulkanNative.CreateImage(_device, &ci, null, out image) != Result.Success)
        {
            if (_diagRemain > 0) { _diagRemain--; _logger?.LogWarning("[VKFDIAG] vkCreateImage（AHB 外部格式）失败"); }
            return false;
        }

        DeviceMemory memory = default;
        ImageView ahbView = default;
        Image rgbaImage = default;
        DeviceMemory rgbaMemory = default;
        ImageView rgbaView = default;
        bool memoryBound = false, rgbaBuilt = false, viewCreated = false, slotOwned = false;
        ImportCommandSlot? importSlot = null;
        try
        {
            // 3) dedicated 内存导入：AHB 导入强制 dedicated（VkMemoryDedicatedAllocateInfo 挂 ImportAndroidHardwareBufferInfoANDROID
            //    的 pNext），allocationSize/memoryTypeBits 以属性查询为权威（规范 VUID，勿用 image memory requirements）。
            // 【关键】Buffer 字段承载 AHardwareBuffer* 的【值】——赋源指针本身（对齐 Windows 路径
            //   Handle = source.Handle）；传 &ahbHandle 会把栈地址当 AHB 解引用（原生崩溃）。
            var dedicated = new MemoryDedicatedAllocateInfo
            {
                SType = StructureType.MemoryDedicatedAllocateInfo,
                Image = image,
            };
            var imp = new ImportAndroidHardwareBufferInfoANDROID
            {
                SType = StructureType.ImportAndroidHardwareBufferInfoAndroid,
                // Buffer 字段类型 nint*（Silk.NET 把 struct AHardwareBuffer 的指针置为 nint*）；
                // 存 AHB 指针【值】= (nint*)source.Handle，勿传局部变量地址（同上）。
                Buffer = (nint*)source.Handle,
                PNext = &dedicated,
            };
            var ai = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                PNext = &imp,
                AllocationSize = props.AllocationSize,
                MemoryTypeIndex = ExternalCompatibleMemoryType(props.MemoryTypeBits),
            };
            if (VulkanNative.AllocateMemory(_device, &ai, null, out memory) != Result.Success)
            {
                if (_diagRemain > 0)
                {
                    _diagRemain--;
                    _logger?.LogWarning($"[VKFDIAG] vkAllocateMemory（AHB 导入）失败: size={props.AllocationSize} memTypeBits=0x{props.MemoryTypeBits:X} 选用memType={ai.MemoryTypeIndex}");
                }
                VulkanNative.DestroyImage(_device, image, null);
                return false;
            }

            if (VulkanNative.BindImageMemory(_device, image, memory, 0) != Result.Success)
            {
                if (_diagRemain > 0) { _diagRemain--; _logger?.LogWarning("[VKFDIAG] vkBindImageMemory（AHB 导入）失败"); }
                VulkanNative.FreeMemory(_device, memory, null);
                VulkanNative.DestroyImage(_device, image, null);
                return false;
            }
            memoryBound = true;
            if (concreteRgba)
            {
                if (!PrepareImportedRgbaLayout(image))
                {
                    VulkanNative.DestroyImage(_device, image, null);
                    VulkanNative.FreeMemory(_device, memory, null);
                    source.LifetimeOwner?.Dispose();
                    return false;
                }
                texture = new VulkanImageResource(_deviceLifetime, _device, image, memory,
                    source.Width, source.Height, PixelFormat.RGBA32, 0, ImageLayout.TransferSrcOptimal,
                    readback: r => ReadbackRgbaToCpu(r), lifetimeOwner: source.LifetimeOwner,
                    deviceCopy: TryCopyImage, operationsLifetime: _operationsLifetime);
                return true;
            }

            // 4) RGBA 目标（内部 Vulkan 图像，交付给调用方拥有）
            Format rgbaFormat = concreteRgba ? Format.R8G8B8A8Unorm : Format.B8G8R8A8Unorm;
            if (!TryCreateRgbaTarget((uint)source.Width, (uint)source.Height, rgbaFormat, out rgbaImage, out rgbaMemory, out rgbaView))
            {
                VulkanNative.DestroyImage(_device, image, null);
                VulkanNative.FreeMemory(_device, memory, null);
                return false;
            }
            rgbaBuilt = true;

            // 5) 按真实 AHB 格式选择普通 RGBA 采样或 YCbCr 转换，不重复色彩转换。
            //    提交段持 _queueGate：与回读路径（Skia 合成消费线程）共用图形队列，VkQueue 须宿主同步。
            lock (_queueGate)
            {
                if (concreteRgba)
                    _rgbaConverter ??= new VulkanRgbaToRgbaConverter(_device, _physicalDevice, _logger);
                else
                    _ycbcrConverter ??= new VulkanYcbcrToRgbaConverter(_device, _physicalDevice, _logger);
                if (!EnsureConvertResources())
                {
                    ReleaseRgbaTarget(rgbaImage, rgbaMemory, rgbaView);
                    rgbaBuilt = false;
                    VulkanNative.DestroyImage(_device, image, null);
                    VulkanNative.FreeMemory(_device, memory, null);
                    return false;
                }

                try
                {
                    if (concreteRgba)
                        _rgbaConverter!.EnsurePipeline(rgbaFormat);
                    else
                        _ycbcrConverter!.EnsurePipeline(rgbaFormat, formatProps.ExternalFormat, formatProps, _drainImports);
                }
                catch (Exception ex)
                {
                    if (_diagRemain > 0) { _diagRemain--; _logger?.LogWarning(ex, "[VKFDIAG] YCbCr 转换管线构建失败"); }
                    ReleaseRgbaTarget(rgbaImage, rgbaMemory, rgbaView);
                    rgbaBuilt = false;
                    VulkanNative.DestroyImage(_device, image, null);
                    VulkanNative.FreeMemory(_device, memory, null);
                    return false;
                }

                ahbView = concreteRgba
                    ? _rgbaConverter!.CreateImageView(image)
                    : _ycbcrConverter!.CreateImageView(image);
                viewCreated = true;

                if (!RecordAndSubmitAhbConversion(image, ahbView, rgbaImage, rgbaView, (uint)source.Width, (uint)source.Height, rgbaFormat,
                        concreteRgba,
                        out Fence completionFence, out CommandBuffer submittedCommand, out Framebuffer framebuffer,
                        out DescriptorSet descriptorSet, out importSlot))
                {
                    if (concreteRgba)
                        _rgbaConverter!.DestroyImageView(ahbView);
                    else
                        _ycbcrConverter!.DestroyImageView(ahbView);
                    viewCreated = false;
                    ReleaseRgbaTarget(rgbaImage, rgbaMemory, rgbaView);
                    rgbaBuilt = false;
                    VulkanNative.DestroyImage(_device, image, null);
                    VulkanNative.FreeMemory(_device, memory, null);
                    return false;
                }

                RegisterImportSlot(completionFence, submittedCommand,
                    release: () =>
                    {
                        importSlot = null;
                        if (concreteRgba)
                        {
                            _rgbaConverter!.ReleaseExternalFramebuffer(framebuffer);
                            _rgbaConverter.ReleaseExternalDescriptorSet(descriptorSet);
                            _rgbaConverter.DestroyImageView(ahbView);
                        }
                        else
                        {
                            _ycbcrConverter!.ReleaseExternalFramebuffer(framebuffer);
                            _ycbcrConverter.DestroyImageView(ahbView);
                        }
                        VulkanNative.DestroyImage(_device, image, null);
                        VulkanNative.FreeMemory(_device, memory, null);
                        source.LifetimeOwner?.Dispose();
                    },
                    abort: () =>
                    {
                        importSlot = null;
                        if (framebuffer.Handle != 0)
                        {
                            if (concreteRgba)
                            {
                                _rgbaConverter!.ReleaseExternalFramebuffer(framebuffer);
                                _rgbaConverter.ReleaseExternalDescriptorSet(descriptorSet);
                            }
                            else _ycbcrConverter!.ReleaseExternalFramebuffer(framebuffer);
                        }
                        if (concreteRgba) _rgbaConverter!.DestroyImageView(ahbView);
                        else _ycbcrConverter!.DestroyImageView(ahbView);
                        ReleaseRgbaTarget(rgbaImage, rgbaMemory, rgbaView);
                        VulkanNative.DestroyImage(_device, image, null);
                        VulkanNative.FreeMemory(_device, memory, null);
                        source.LifetimeOwner?.Dispose();
                    });
                slotOwned = true;
                viewCreated = false;
                memoryBound = false;
                rgbaBuilt = false;
            }

            texture = new VulkanImageResource(_deviceLifetime, _device, rgbaImage, rgbaMemory,
                source.Width, source.Height, concreteRgba ? PixelFormat.RGBA32 : PixelFormat.BGRA32, 0, ImageLayout.TransferSrcOptimal,
                readback: r => ReadbackRgbaToCpu(r), deviceCopy: TryCopyImage, operationsLifetime: _operationsLifetime);
            return true;
        }
        catch
        {
            if (importSlot is not null)
                AbortImportSlot(importSlot);
            if (importSlot is null && !slotOwned && viewCreated)
            {
                if (concreteRgba) _rgbaConverter?.DestroyImageView(ahbView);
                else _ycbcrConverter?.DestroyImageView(ahbView);
            }
            if (rgbaBuilt) ReleaseRgbaTarget(rgbaImage, rgbaMemory, rgbaView);
            if (memoryBound) VulkanNative.FreeMemory(_device, memory, null);
            VulkanNative.DestroyImage(_device, image, null);
            throw;
        }
    }

    /// <summary>
    /// 在独立命令缓冲内记录 AHB 外部格式图像到 RGBA 的转换，不等待全图形队列。
    /// 与 NV12 转码共用命令池、在途槽和图形队列。
    /// </summary>
    /// <param name="ahbImage">导入的 AHB 源图像。</param>
    /// <param name="ahbView">源图像的 YCbCr 采样视图。</param>
    /// <param name="rgbaImage">转换目标图像。</param>
    /// <param name="rgbaView">转换目标视图。</param>
    /// <param name="width">帧宽度（像素）。</param>
    /// <param name="height">帧高度（像素）。</param>
    /// <param name="rgbaFormat">目标像素格式。</param>
    /// <param name="concreteRgba">源是否为普通 RGBA，而非 YCbCr 外部格式。</param>
    /// <param name="descriptorSet">输出：普通 RGBA 分支的槽内描述符集。</param>
    /// <param name="completionFence">输出：本次提交的独立围栏。</param>
    /// <param name="submittedCommand">输出：本次提交的命令缓冲。</param>
    /// <param name="framebuffer">输出：本槽 framebuffer。</param>
    /// <param name="importSlot">输出：已选择、可用于登记清理责任的槽。</param>
    /// <returns>提交成功返回 true；失败返回 false。</returns>
    private unsafe bool RecordAndSubmitAhbConversion(Image ahbImage, ImageView ahbView, Image rgbaImage, ImageView rgbaView, uint width, uint height, Format rgbaFormat,
        bool concreteRgba,
        out Fence completionFence, out CommandBuffer submittedCommand, out Framebuffer framebuffer,
        out DescriptorSet descriptorSet, out ImportCommandSlot importSlot)
    {
        completionFence = default;
        submittedCommand = default;
        framebuffer = default;
        descriptorSet = default;
        importSlot = null!;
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
            if (concreteRgba)
            {
                descriptorSet = _rgbaConverter!.AllocateExternalDescriptorSet();
                framebuffer = _rgbaConverter.ConvertExternal(command, ahbImage, ahbView,
                    width, height, rgbaImage, rgbaView, descriptorSet);
            }
            else
            {
                framebuffer = _ycbcrConverter!.Convert(command, ahbImage, ahbView,
                    width, height, rgbaFormat, rgbaImage, rgbaView);
            }
        }
        catch
        {
            // 把命令缓冲移出 recording 状态（与 NV12 转码同手法），避免 ResetCommandBuffer 返回 VK_NOT_READY。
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
