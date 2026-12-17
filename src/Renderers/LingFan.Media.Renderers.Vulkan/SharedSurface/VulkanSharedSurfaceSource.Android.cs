using LingFan.Media.GPUShare.Android;

namespace LingFan.Media.Renderers.Vulkan;

/// <summary>
/// Vulkan 共享表面源（no-airspace 纯无空域生产者）：把软帧渲染进一块<b>可外部导出</b>的
/// Vulkan 离屏 <see cref="Image"/>，经外部内存句柄交给宿主合成器直接导入采样，从而实现
/// 「无空域、纯控件级」的 GPU 上屏——<b>Vulkan 渲染 Vulkan 自己的</b>，不跨界喂 D3D11 组合器。
/// </summary>
/// <remarks>
/// <para><b>这是渲染器层唯一碰 Vulkan 具体 API 的地方</b>。其余层（Avalonia <c>CompositionVideoRenderer</c>）
/// 只看到 <see cref="SharedGpuSurfaceDescriptor"/>（外部内存句柄 + 信号量对），<b>不引用任何 GPU 库</b>，
/// 从而达成「不绑定具体 GPU、低耦合」的架构诉求，严守「各 Renderer 管好自身（无头/有头/无空域）」架构原则。</para>
/// <para><b>零拷贝路径</b>：软帧（NV12/NV21/YUV420P/YUV422P/YUV444P/BGRA/RGBA）的 Y/U/V 平面上传到 GPU 纹理后
/// 由 <see cref="VulkanShaderPipeline"/> 完成 YUV->RGB + 缩放，写入可导出离屏图像；该图像由宿主合成器
/// 经 <c>VkImportMemoryWin32HandleInfoKHR</c> / <c>VkImportMemoryFdInfoKHR</c> 直接导入采样，无 CPU 回读、无独占 HWND。</para>
/// <para><b>同步模型（Semaphores，Vulkan 原生机制）</b>：</para>
/// <list type="bullet">
/// <item>生产者（本源）写完后 signal <c>ConsumerWait</c> 信号量（消费方据此等待「内容就绪」）；</item>
/// <item>消费方采样完成后 signal <c>ConsumerSignal</c> 信号量（生产者据此等待「表面已归还，可覆写」）；</item>
/// <item>生产者每帧等待 <c>ConsumerSignal</c>（消费方归还表面）后再写，写完后 signal <c>ConsumerWait</c>；
/// 提交入队后以 16ms 分片等待该次提交完成，未完成时继续等待并记握手等待日志——提交后的帧不丢弃
/// （提交已消费 <c>ConsumerSignal</c>，丢帧会断掉握手链）。两信号量均经外部句柄导出，消费方导入一次长期使用。</item>
/// </list>
/// <para><b>握手初始化</b>：二进制信号量默认未信号。生产者首帧须等待 <c>ConsumerSignal</c>，故创建时以一次
/// signal-only 提交将其初始化为信号态，避免首帧永久阻塞。</para>
/// <para><b>异步策略</b>：<see cref="TryWriteFrame"/> 同步（native 分类）——GPU 命令提交无真实 I/O await，
/// 补 async 即伪异步；Fence 以 16ms 分片等待提交完成，未完成时继续等待（不丢提交后的帧）。</para>
/// <para><b>线程</b>：由管线线程调用；共享 Vulkan 设备已开启多线程保护（见 <see cref="VulkanRendererFactory"/>），
/// 信号量握手负责与 Avalonia 合成线程的跨线程同步。</para>
/// <para><b>AOT 兼容</b>：sealed 类，裸 vtable 互操作，无反射。</para>
/// </remarks>
internal sealed unsafe partial class VulkanSharedSurfaceSource : ISharedGpuSurfaceSource
{
    // 信号量握手键（Semaphores 模型不使用 keyed mutex，恒为 0）
    // Android 平台实现（AHB 零拷贝全家：YCbCr/RGBA 转换、直采样描述符、分步提交、退役环）

    // Android 零拷贝稳健层：解码侧 AHB 仅作 SOURCE——经 YCbCr 转换渲进 plain 内部 RGBA 图像
    // （_convertImage，用法与 VulkanGpuFrameProducer.TryCreateRgbaTarget 完全同款），再 vkCmdCopyImage
    // 拷进普通 Vulkan 外部图像 _sharedImage（OpaqueFd 导出交合成器）。此 GPU->GPU 拷贝为零 CPU 像素拷贝；
    // _sharedImage 现为普通 Vulkan 图像（与 Linux 完全一致），规避 AHB gralloc fd 经 OPAQUE_FD 重导入的
    // stride 失配（VK_ERROR_INVALID_EXTERNAL_HANDLE_KHR）。仅 Android 启用内部 _convertImage。
    private Image _convertImage;
    private DeviceMemory _convertMemory;
    private ImageView _convertView;

    // _sharedImage 当前交付槽位是否已进入 TransferDstOptimal（跨命令缓冲持久；尺寸变化时重建归零）。

    // Android AHB 诊断/自提交标志：AHB 路径改为「转换」「拷贝」两步分提交以隔离 Mali DEVICE_LOST
    // （发生在 AHB YCbCr 采样，还是写入导入的 AHB 离屏）。置位后 TryWriteFrame 跳过公共提交段（已在内部完成）。
    private bool _ahbSelfSubmitted;

    // AHB YCbCr 转换建议值诊断仅打印一次。
    private bool _ahbYcbcrDiagLogged;
    private bool _ahbRgbaDiagLogged;

    // AHB 直采样（DIRECT，Android RGBA 零队列提交路径）
    // 导入图像退役环：导入内存持有驱动侧 AHB 引用（钉住 gralloc 缓冲，ImageReader 无法复用），
    // 交付后延迟 N 帧销毁导入，确保 Skia 在自身帧提交内的采样早已执行完毕。
    private readonly Queue<(Image Image, DeviceMemory Memory)> _ahbDirectRetire = new();
    private const int AhbDirectRetireDepth = 8;
    private bool _ahbDirectDiagLogged;
    /// <summary>
    /// 记录 AHB 帧的 GPU 零拷贝转换：把 MediaCodec 产出的 AHardwareBuffer 经
    /// <c>VK_ANDROID_external_memory_android_hardware_buffer</c> 导入为 VkImage，再在同命令缓冲内
    /// 把像素转进共享离屏表面（<c>_sharedImage</c>），全程零 CPU 像素拷贝、零跨队列竞态
    /// （与生产者自身 <c>_queue</c> 同一提交）。按 AHB 是否含外部格式分两条路径：
    /// <list type="bullet">
    /// <item><description>外部格式（YUV）：经 <see cref="VulkanYcbcrToRgbaConverter"/> 做 YUV->RGB。</description></item>
    /// <item><description>非外部格式（RGBA，ImageReader 以 Rgba8888 产出）：经 <see cref="VulkanRgbaToRgbaConverter"/>
    /// 普通采样直渲，绕开 Adreno 对「外部格式 YUV AHB + YCbCr 采样」的原生空指针崩溃。</description></item>
    /// </list>
    /// 复用 <c>VulkanGpuFrameProducer.TryImportAndroidAHardwareBuffer</c> 已验证的导入范式
    /// （含 <c>Buffer=(nint*)ahb.AhbHandle</c> 传值，规避把栈地址当 AHB 解引用的原生崩溃）。
    /// </summary>
    /// <param name="ahb">解码侧 AHB 帧资源（借用，不释放）。</param>
    /// <param name="w">帧宽（像素）。</param>
    /// <param name="h">帧高（像素）。</param>
    /// <returns>是否成功记录命令（true 时命令缓冲由本方法或调用方提交）。</returns>
    private bool TryRecordAhbConversion(AndroidHardwareBufferFrameResource ahb, int w, int h)
    {
        if (!_isAndroid)
            return false; // AHB 导入仅 Android 路径
        if (!VulkanNative.HasAndroidHardwareBufferProperties || !VulkanNative.HasSamplerYcbcrConversion)
        {
            _logger.LogTrace("AHB 导入不可用：AHB 扩展或 samplerYcbcrConversion 未解析，交回软帧回退。");
            return false;
        }

        CommandBufferBeginInfo beginInfo = new()
        {
            SType = StructureType.CommandBufferBeginInfo,
            Flags = CommandBufferUsageFlags.OneTimeSubmitBit,
        };
        if (VulkanNative.BeginCommandBuffer(_commandBuffer, ref beginInfo) != Result.Success)
        {
            _logger.LogWarning("Vulkan 共享表面 BeginCommandBuffer（AHB）失败。");
            return false;
        }

        // 1) 查询 AHB 属性：externalFormat / 转换建议值 / 内存参数（AHB 导入权威值）。
        AndroidHardwareBufferFormatPropertiesANDROID formatProps = new()
        {
            SType = StructureType.AndroidHardwareBufferFormatPropertiesAndroid,
        };
        AndroidHardwareBufferPropertiesANDROID props = new()
        {
            SType = StructureType.AndroidHardwareBufferPropertiesAndroid,
            PNext = &formatProps,
        };
        if (VulkanNative.GetAndroidHardwareBufferPropertiesANDROID(_device, ahb.AhbHandle, &props) != Result.Success)
        {
            _logger.LogTrace("vkGetAndroidHardwareBufferPropertiesANDROID 失败（AHB 转换）。");
            VulkanNative.ResetCommandBuffer(_commandBuffer, 0);
            return false;
        }
        // 2) 分支：按 AHB 是否真·YUV 外部格式选择转换路径。
        //    判别权威信号 = SuggestedYcbcrModel（vkGetAndroidHardwareBufferPropertiesANDROID 返回）：
        //    - RgbIdentity：concrete RGBA AHB（GLES 桥接以 R8G8B8A8 产出，YUV->RGB 已在 GLES 阶段完成），
        //      普通 RGBA 采样直渲（TryRecordAhbConversionRgba），不可再做 YCbCr 转换（驱动空指针崩溃）。
        //    - 其余 Ycbcr* 模型：真 YUV AHB，走 YCbCr 转换路径。
        //    注意 RGBA AHB 的 ExternalFormat 也非零，不能用 ExternalFormat==0 判别 RGBA。
        if (formatProps.SuggestedYcbcrModel == SamplerYcbcrModelConversion.RgbIdentity)
            return TryRecordAhbConversionRgba(ahb, w, h);

        // 2) 外部格式 VkImage：UNDEFINED + AHB 句柄类型 + externalFormat；仅 SAMPLED 用法。
        ExternalFormatANDROID extFormat = new()
        {
            SType = StructureType.ExternalFormatAndroid,
            ExternalFormat = formatProps.ExternalFormat,
        };
        ExternalMemoryImageCreateInfo extMem = new()
        {
            SType = StructureType.ExternalMemoryImageCreateInfo,
            HandleTypes = ExternalMemoryHandleTypeFlags.AndroidHardwareBufferBitAndroid,
            PNext = &extFormat,
        };
        ImageCreateInfo ci = new()
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = Format.Undefined,
            Extent = new Extent3D((uint)w, (uint)h, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.SampledBit,
            SharingMode = SharingMode.Exclusive,
            InitialLayout = ImageLayout.Undefined,
            PNext = &extMem,
        };
        Image ahbImage = default;
        if (VulkanNative.CreateImage(_device, &ci, null, out ahbImage) != Result.Success)
        {
            _logger.LogTrace("vkCreateImage（AHB 外部格式）失败。");
            VulkanNative.ResetCommandBuffer(_commandBuffer, 0);
            return false;
        }

        DeviceMemory ahbMemory = default;
        ImageView ahbView = default;
        bool memBound = false, viewCreated = false;
        try
        {
            // 3) dedicated 内存导入：Buffer 须存 AHardwareBuffer* 的【值】=(nint*)ahb.AhbHandle
            //    （勿传局部变量地址，驱动会把栈地址当 AHB 解引用，原生崩溃）。
            var dedicated = new MemoryDedicatedAllocateInfo
            {
                SType = StructureType.MemoryDedicatedAllocateInfo,
                Image = ahbImage,
            };
            var imp = new ImportAndroidHardwareBufferInfoANDROID
            {
                SType = StructureType.ImportAndroidHardwareBufferInfoAndroid,
                Buffer = (nint*)ahb.AhbHandle,
                PNext = &dedicated,
            };
            var ai = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                PNext = &imp,
                AllocationSize = props.AllocationSize,
                MemoryTypeIndex = ExternalCompatibleMemoryType(props.MemoryTypeBits),
            };
            if (VulkanNative.AllocateMemory(_device, &ai, null, out ahbMemory) != Result.Success)
            {
                _logger.LogTrace("vkAllocateMemory（AHB 导入）失败。");
                VulkanNative.DestroyImage(_device, ahbImage, null);
                VulkanNative.ResetCommandBuffer(_commandBuffer, 0);
                return false;
            }
            if (VulkanNative.BindImageMemory(_device, ahbImage, ahbMemory, 0) != Result.Success)
            {
                _logger.LogTrace("vkBindImageMemory（AHB 导入）失败。");
                VulkanNative.FreeMemory(_device, ahbMemory, null);
                VulkanNative.DestroyImage(_device, ahbImage, null);
                VulkanNative.ResetCommandBuffer(_commandBuffer, 0);
                return false;
            }
            memBound = true;

            // 4) YCbCr 转换管线 + 采样视图
            _ycbcrConverter ??= new VulkanYcbcrToRgbaConverter(_device, _physicalDevice, _logger);
            _ycbcrConverter.EnsurePipeline(_surfaceVkFormat, formatProps.ExternalFormat, formatProps);
            ahbView = _ycbcrConverter.CreateImageView(ahbImage);
            viewCreated = true;

            // 【诊断】一次性打印解码侧 AHB 的 YCbCr 转换建议值（Mali 采样正确性锚点）。
            if (!_ahbYcbcrDiagLogged)
            {
                _ahbYcbcrDiagLogged = true;
                _logger.LogInformation(
                    "[AHB-DIAG] 解码侧 AHB 外部格式 externalFormat=0x{Ext:X} model={Model} range={Range} " +
                    "xOff={XOff} yOff={YOff} comp=({R},{G},{B},{A}) formatFeatures=0x{Feat:X}",
                    formatProps.ExternalFormat, formatProps.SuggestedYcbcrModel, formatProps.SuggestedYcbcrRange,
                    formatProps.SuggestedXChromaOffset, formatProps.SuggestedYChromaOffset,
                    formatProps.SamplerYcbcrConversionComponents.R, formatProps.SamplerYcbcrConversionComponents.G,
                    formatProps.SamplerYcbcrConversionComponents.B, formatProps.SamplerYcbcrConversionComponents.A,
                    (ulong)formatProps.FormatFeatures);
            }

            // 5) AHB 源 -> 渲染进【plain 内部 RGBA 目标】_convertImage（Android）/ _sharedImage（Win/Linux）。
            //    Android 走「分步提交」以隔离 Mali DEVICE_LOST 的发生步：先单独提交转换（AHB YCbCr 采样），
            //    再单独提交拷贝（写入共享离屏 _sharedImage）。任一步 DEVICE_LOST 即在日志定位。
            Image convertTarget = _isAndroid ? _convertImage : _sharedImages[0];
            ImageView convertView = _isAndroid ? _convertView : _sharedImageViews[0];
            _logger.LogTrace("[AHB-DIAG] 进入 Convert（AHB→_convertImage GPU 绘制）{W}x{H}", w, h);
            _ycbcrConverter.Convert(_commandBuffer, ahbImage, ahbView, (uint)w, (uint)h,
                _surfaceVkFormat, convertTarget, convertView);
            _logger.LogTrace("[AHB-DIAG] Convert 记录完成，准备分步提交");

            // 6) Android：分步提交。先提交并等待转换（AHB->_convertImage），隔离 AHB 采样是否触发设备级错误。
            if (_isAndroid)
            {
                if (!SubmitAhbStep("AHB-YCbCr采样转换", w, h))
                {
                    _ycbcrConverter.DestroyImageView(ahbView);
                    viewCreated = false;
                    VulkanNative.DestroyImage(_device, ahbImage, null);
                    VulkanNative.FreeMemory(_device, ahbMemory, null);
                    return false;
                }
                // 销毁瞬态 AHB 侧资源（转换已完成并等待）。
                _ycbcrConverter.DestroyImageView(ahbView);
                viewCreated = false;
                VulkanNative.DestroyImage(_device, ahbImage, null);
                VulkanNative.FreeMemory(_device, ahbMemory, null);

                // 7) 拷贝：_convertImage(TransferSrcOptimal) -> 共享离屏 _sharedImage（仅 TRANSFER_DST）。
                VulkanNative.ResetCommandBuffer(_commandBuffer, 0);
                CommandBufferBeginInfo begin2 = new()
                {
                    SType = StructureType.CommandBufferBeginInfo,
                    Flags = CommandBufferUsageFlags.OneTimeSubmitBit,
                };
                if (VulkanNative.BeginCommandBuffer(_commandBuffer, ref begin2) != Result.Success)
                {
                    _logger.LogWarning("[AHB-DIAG] 拷贝 BeginCommandBuffer 失败。");
                    return false;
                }
                CopyToSharedImage(_commandBuffer, ImageLayout.TransferSrcOptimal, w, h);
                if (!SubmitAhbStep("拷贝进共享离屏_sharedImage", w, h))
                    return false;
                _ahbSelfSubmitted = true; // 已自提交，TryWriteFrame 跳过公共提交段
                return true;
            }

            // 非 Android：同命令缓冲内转换完成，公共提交段负责提交。销毁瞬态 AHB 侧资源（GPU 等待在公共提交段）。
            _ycbcrConverter.DestroyImageView(ahbView);
            viewCreated = false;
            VulkanNative.DestroyImage(_device, ahbImage, null);
            VulkanNative.FreeMemory(_device, ahbMemory, null);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Vulkan 共享表面 AHB 转换记录失败，交回软帧回退。");
            if (viewCreated) _ycbcrConverter?.DestroyImageView(ahbView);
            if (memBound) VulkanNative.FreeMemory(_device, ahbMemory, null);
            if (ahbImage.Handle != 0) VulkanNative.DestroyImage(_device, ahbImage, null);
            VulkanNative.ResetCommandBuffer(_commandBuffer, 0);
            return false;
        }
    }

}
