namespace LingFan.Media.GPUShare.Vulkan;

public sealed unsafe partial class VulkanRgbaToRgbaConverter
{
    private readonly HashSet<ulong> _externalFramebuffers = [];

    /// <summary>记录普通 RGBA 转换，并返回随提交槽保留的 framebuffer。</summary>
    /// <param name="cmd">正在记录的命令缓冲。</param>
    /// <param name="source">普通 RGBA 源图像。</param>
    /// <param name="sourceView">源图像视图。</param>
    /// <param name="width">目标宽度。</param>
    /// <param name="height">目标高度。</param>
    /// <param name="target">调用方拥有的目标图像。</param>
    /// <param name="targetView">目标图像视图。</param>
    /// <param name="descriptorSet">本槽独立的描述符集。</param>
    /// <returns>本槽的 framebuffer，须在转换完成后归还。</returns>
    internal Framebuffer ConvertExternal(CommandBuffer cmd, Image source, ImageView sourceView,
        uint width, uint height, Image target, ImageView targetView, DescriptorSet descriptorSet)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_pipeline.Handle == 0)
            throw new InvalidOperationException("管线尚未创建（须先调用 EnsurePipeline）。");

        Framebuffer framebuffer = CreateExternalFramebuffer(targetView, width, height);
        try
        {
            RenderInto(cmd, source, sourceView, width, height, target, framebuffer, descriptorSet);
            return framebuffer;
        }
        catch
        {
            ReleaseExternalFramebuffer(framebuffer);
            throw;
        }
    }

    /// <summary>分配一枚与当前管线兼容的槽内描述符集。</summary>
    internal DescriptorSet AllocateExternalDescriptorSet()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var layout = _descriptorSetLayout;
        var info = new DescriptorSetAllocateInfo
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _descriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = &layout,
        };
        if (VulkanNative.AllocateDescriptorSets(_device, &info, out DescriptorSet set) != Result.Success)
            throw new InvalidOperationException("vkAllocateDescriptorSets（RGBA 转换槽）失败。");
        return set;
    }

    /// <summary>在 GPU 完成对应转换后归还描述符集。</summary>
    internal void ReleaseExternalDescriptorSet(DescriptorSet descriptorSet)
    {
        if (descriptorSet.Handle == 0 || _descriptorPool.Handle == 0) return;
        Result result = VulkanNative.FreeDescriptorSets(_device, _descriptorPool, 1, &descriptorSet);
        if (result != Result.Success)
            throw new InvalidOperationException($"vkFreeDescriptorSets（RGBA 转换槽）失败: {result}");
    }

    /// <summary>在 GPU 完成对应转换后销毁槽内 framebuffer。</summary>
    internal void ReleaseExternalFramebuffer(Framebuffer framebuffer)
    {
        if (framebuffer.Handle != 0)
            VulkanNative.DestroyFramebuffer(_device, framebuffer, null);
        _externalFramebuffers.Remove(framebuffer.Handle);
    }

    /// <summary>销毁仍在槽内持有的 framebuffer，仅在所属工作已全部结束时调用。</summary>
    private void ReleaseExternalFramebuffers()
    {
        foreach (ulong handle in _externalFramebuffers)
            VulkanNative.DestroyFramebuffer(_device, new Framebuffer(handle), null);
        _externalFramebuffers.Clear();
    }

    private Framebuffer CreateExternalFramebuffer(ImageView view, uint width, uint height)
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
            throw new InvalidOperationException("vkCreateFramebuffer（RGBA 转换槽）失败。");
        _externalFramebuffers.Add(framebuffer.Handle);
        return framebuffer;
    }
}
