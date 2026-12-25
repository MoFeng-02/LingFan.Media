using System.Runtime.InteropServices;

namespace LingFan.Media.Renderers.Vulkan;

/// <summary>
/// Vulkan GPU 渲染管线：全屏三角形 + Fragment Shader 完成 YUV->RGB 转换与缩放。
/// </summary>
/// <remarks>
/// <para>职责：替代 <see cref="VulkanRenderer"/> 中软帧 YUV 格式的 CPU 逐像素转换，
/// 将 NV12/NV21/YUV420P/YUV422P/YUV444P 的 Y/U/V 平面上传到 GPU 纹理后由 Shader 采样转换，
/// CPU 仅搬运原始平面数据（1080p NV12 约 3MB），彻底消除 CPU 转换瓶颈。</para>
/// <para>着色器源（唯一真源 <c>Targets/Vulkan/Shaders/</c>）用 GLSL 预编译为 SPIR-V（<c>glslang -V</c>），由构建期 MSBuild 目标
/// （共享 <c>Targets/Vulkan/VulkanShaderBytes.targets</c>，跨平台内联任务）转成 <c>EmbeddedShaders</c> 类的
/// <see langword="byte"/>[] 字面量
/// 编译进程序集（见 <c>Shaders.g.cs</c>，位于 obj 中间目录，不进源码树）；
/// NativeAOT 下无运行时编译、无 <see cref="System.Reflection.Assembly"/> 资源访问，trim/AOT 绝对安全。</para>
/// <para>异步策略：全部同步原生调用（无 I/O await），与 <see cref="VulkanRenderer.Present"/> 的 sync-only 分类一致。</para>
/// <para>线程安全：由 <see cref="VulkanRenderer"/> 的 <c>_gate</c> 锁串行化调用，本类不再加锁。</para>
/// </remarks>
internal sealed unsafe partial class VulkanShaderPipeline : IDisposable
{
    private readonly PhysicalDevice _physicalDevice;
    private readonly Device _device;

    // 着色器模块（预编译 SPIR-V）
    private ShaderModule _vertModule;
    private ShaderModule _fragModule;

    // 管线对象
    private DescriptorSetLayout _descriptorSetLayout;
    private PipelineLayout _pipelineLayout;
    private RenderPass _renderPass;
    private Pipeline _pipeline;
    private Sampler _sampler;
    private DescriptorPool _descriptorPool;
    // 每帧环槽一个描述符集：槽平面重建后只更新该槽的集，在途帧的集永不被改写
    // （vkUpdateDescriptorSets 禁止更新仍被在途命令缓冲引用的描述符集）。
    private readonly DescriptorSet[] _descriptorSets = new DescriptorSet[VulkanRenderer.FrameRingSize];

    // SwapChain 相关（尺寸/格式变化时需重建）
    private Format _swapchainFormat;
    private Extent2D _swapchainExtent;
    private Image[] _swapchainImages = [];
    private ImageView[] _swapchainImageViews = [];
    private Framebuffer[] _framebuffers = [];

    // 离屏（no-airspace）渲染相关：把帧渲染进一块固定、可外部导出的 VkImage（SharedSurfaceSource 持有）。
    // 与 SwapChain 路径共用着色器/描述符/采样器/管线布局，仅 RenderPass/Pipeline/Framebuffer 独立。
    private Format _offscreenFormat;
    private Extent2D _offscreenExtent;
    private ImageView _offscreenImageView;
    private RenderPass _offscreenRenderPass;
    private Pipeline _offscreenPipeline;
    private Framebuffer _offscreenFramebuffer;

    // 离屏路径自有 staging 缓冲（上传软件帧平面数据），与 SwapChain 路径的 staging 解耦。
    private Buffer _stagingBuffer;
    private DeviceMemory _stagingMemory;
    private ulong _stagingBufferSize;
    private void* _stagingMapped;

    // 帧平面纹理缓存：每帧环槽一份（每槽至多 3 平面），仅该槽尺寸/格式变化时重建。
    // 槽复用前调用方已等同槽围栏（BeginFrameRing；离屏路径每帧提交后等待），旧平面的 GPU 读取必已完成。
    private readonly PlaneSlot[] _planeSlots;

    // 单个帧环槽的平面纹理组（图像/内存/视图 + 尺寸格式缓存）。
    private sealed class PlaneSlot
    {
        public readonly Image[] Images = new Image[3];
        public readonly DeviceMemory[] Memories = new DeviceMemory[3];
        public readonly ImageView[] Views = new ImageView[3];
        public int CachedWidth;
        public int CachedHeight;
        public PixelFormat CachedFormat = (PixelFormat)(-1);
    }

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

    private const int FormatDirect = 0;
    private const int FormatPlanar = 1;
    private const int FormatNv12 = 2;
    private const int FormatNv21 = 3;

    public VulkanShaderPipeline(PhysicalDevice physicalDevice, Device device)
    {
        _physicalDevice = physicalDevice;
        _device = device;
        _planeSlots = new PlaneSlot[VulkanRenderer.FrameRingSize];
        for (int i = 0; i < _planeSlots.Length; i++)
            _planeSlots[i] = new PlaneSlot();
    }

    /// <summary>渲染帧到指定 RenderPass/Pipeline/Framebuffer（SwapChain 与离屏共用此核心路径）。</summary>
    /// <param name="cmd">正在记录的 Command Buffer。</param>
    /// <param name="renderPass">目标 RenderPass（SwapChain 或离屏）。</param>
    /// <param name="pipeline">目标图形管线（与 renderPass 配套）。</param>
    /// <param name="framebuffer">目标 Framebuffer。</param>
    /// <param name="extent">渲染区域尺寸（像素）。</param>
    /// <param name="sw">软件帧资源（YUV/BGRA/RGBA 平面数据）。</param>
    /// <param name="dstRect">目标矩形（framebuffer 内，单位像素）。</param>
    /// <param name="srcCrop">源裁剪 UV（相对源帧的 [u0,v0,u1,v1]）。</param>
    /// <param name="stagingBuffer">已持久映射的 staging 缓冲。</param>
    /// <param name="stagingMapped">staging 持久映射指针。</param>
    /// <param name="stagingBufferSize">staging 缓冲大小（字节）。</param>
    /// <param name="slot">帧环槽索引：平面纹理与描述符集按槽取用；离屏路径固定 0。</param>
    /// <param name="flipY">是否在着色器里预翻转 V 坐标（消费方自下而上取行时传 false）。</param>
    private void RenderFrameTo(
        CommandBuffer cmd,
        RenderPass renderPass,
        Pipeline pipeline,
        Framebuffer framebuffer,
        Extent2D extent,
        ISoftwareFrameResource sw,
        (int X, int Y, int W, int H) dstRect,
        (float U0, float V0, float U1, float V1) srcCrop,
        Buffer stagingBuffer,
        void* stagingMapped,
        ulong stagingBufferSize,
        int slot,
        bool flipY = true)
    {
        int w = sw.Width, h = sw.Height;
        EnsurePlaneImages(w, h, sw.Format, slot);
        UploadPlanes(sw, stagingBuffer, stagingMapped, stagingBufferSize, cmd, slot);

        // 转换平面纹理为 ShaderReadOnlyOptimal
        Image[] planeImages = _planeSlots[slot].Images;
        for (int i = 0; i < planeImages.Length; i++)
        {
            if (planeImages[i].Handle == 0) continue;
            TransitionImageLayout(cmd, planeImages[i], ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal,
                AccessFlags.TransferWriteBit, AccessFlags.ShaderReadBit,
                PipelineStageFlags.TransferBit, PipelineStageFlags.FragmentShaderBit);
        }

        // 开始 RenderPass（清黑底，loadOp=Clear）
        ClearColorValue clearColor = new() { Float32_0 = 0, Float32_1 = 0, Float32_2 = 0, Float32_3 = 0 };
        ClearValue clearValue = new() { Color = clearColor };
        RenderPassBeginInfo rpBegin = new()
        {
            SType = StructureType.RenderPassBeginInfo,
            RenderPass = renderPass,
            Framebuffer = framebuffer,
            RenderArea = new Rect2D
            {
                Offset = new Offset2D(0, 0),
                Extent = extent,
            },
            ClearValueCount = 1,
            PClearValues = &clearValue,
        };
        VulkanNative.CmdBeginRenderPass(cmd, &rpBegin, SubpassContents.Inline);

        VulkanNative.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline);

        Viewport viewport = new()
        {
            X = dstRect.X,
            Y = dstRect.Y,
            Width = dstRect.W,
            Height = dstRect.H,
            MinDepth = 0f,
            MaxDepth = 1f,
        };
        VulkanNative.CmdSetViewport(cmd, 0, 1, &viewport);

        Rect2D scissor = new()
        {
            Offset = new Offset2D(dstRect.X, dstRect.Y),
            Extent = new Extent2D((uint)dstRect.W, (uint)dstRect.H),
        };
        VulkanNative.CmdSetScissor(cmd, 0, 1, &scissor);

        int shaderFormat = sw.Format switch
        {
            PixelFormat.BGRA32 or PixelFormat.RGBA32 => FormatDirect,
            PixelFormat.YUV420P or PixelFormat.YUV422P or PixelFormat.YUV444P => FormatPlanar,
            PixelFormat.NV12 => FormatNv12,
            PixelFormat.NV21 => FormatNv21,
            _ => throw new NotSupportedException($"Vulkan Shader 管线不支持像素格式 {sw.Format}。"),
        };

        // Vulkan 片段着色器输出按通道名（R/G/B/A）映射到 attachment 格式分量，
        // 与 D3D11 行为一致，无需手动根据 attachment 是 BGRA/RGBA 交换 R/B。
        // 保留 push_constant 字段供未来需要显式重排的场景，当前恒 0。
        int isBgra = 0;

        // 正高度 viewport 把 NDC y=+1 映射到 framebuffer 底部，导致画面上下颠倒；
        // 在片段着色器里预翻转纹理 V 坐标，使最终呈现直立。
        // 目标为离屏共享表面且消费方按图像内存自下而上取行时（Linux opaque fd 导入）传 false 抵消此翻转。
        int flipYFlag = flipY ? 1 : 0;

        PushConstants pc = new();
        pc.SrcCrop[0] = srcCrop.U0;
        pc.SrcCrop[1] = srcCrop.V0;
        pc.SrcCrop[2] = srcCrop.U1;
        pc.SrcCrop[3] = srcCrop.V1;
        pc.Format = shaderFormat;
        pc.IsBgra = isBgra;
        pc.FlipY = flipYFlag;
        pc.Pad = 0;

        VulkanNative.CmdPushConstants(cmd, _pipelineLayout,
            ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
            0, (uint)sizeof(PushConstants), &pc);

        // 描述符集已在该槽平面重建时更新（EnsurePlaneImages），此处直接绑定本槽的集。
        var descriptorSet = _descriptorSets[slot];
        VulkanNative.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout,
            0, 1, &descriptorSet, 0, null);

        VulkanNative.CmdDraw(cmd, 3, 1, 0, 0);
        VulkanNative.CmdEndRenderPass(cmd);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_device.Handle != 0)
        {
            ReleasePlaneImages();
            ReleaseFramebuffersAndViews();
            ReleaseOffscreenFramebuffer();
            ReleaseOffscreenPipelineAndRenderPass();
            ReleasePipelineAndRenderPass();

            // 离屏路径自有 staging 缓冲（与 SwapChain 路径解耦），此处独立释放。
            if (_stagingBuffer.Handle != 0)
            {
                if (_stagingMapped != null)
                {
                    VulkanNative.UnmapMemory(_device, _stagingMemory);
                    _stagingMapped = null;
                }
                VulkanNative.DestroyBuffer(_device, _stagingBuffer, null);
                _stagingBuffer = default;
            }
            if (_stagingMemory.Handle != 0)
            {
                VulkanNative.FreeMemory(_device, _stagingMemory, null);
                _stagingMemory = default;
            }
            _stagingBufferSize = 0;
            // 注意：_offscreenImageView 由共享表面源持有（其底层 VkImage 一并由其释放），此处不销毁。

            if (_sampler.Handle != 0) { VulkanNative.DestroySampler(_device, _sampler, null); _sampler = default; }
            if (_descriptorPool.Handle != 0) { VulkanNative.DestroyDescriptorPool(_device, _descriptorPool, null); _descriptorPool = default; }
            if (_descriptorSetLayout.Handle != 0) { VulkanNative.DestroyDescriptorSetLayout(_device, _descriptorSetLayout, null); _descriptorSetLayout = default; }

            if (_vertModule.Handle != 0) { VulkanNative.DestroyShaderModule(_device, _vertModule, null); _vertModule = default; }
            if (_fragModule.Handle != 0) { VulkanNative.DestroyShaderModule(_device, _fragModule, null); _fragModule = default; }
        }
    }


    // 着色器加载 / 管线创建
}
