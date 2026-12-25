namespace LingFan.Media.Abstractions;

/// <summary>
/// 中立 GPU 纹理帧资源契约（跨层共享，零外部引用）。
/// </summary>
/// <remarks>
/// <para>由具体渲染器/后端实现（如 <c>LingFan.Media.Renderers.Vulkan.VulkanImageResource</c>），
/// 供 Avalonia / Outputs 等层以平台无关方式消费 GPU 纹理（例如 CPU 回读后送入 Skia WriteableBitmap 回退路径），
/// 而无需引用具体渲染器模块，严守依赖倒置。与 <see cref="IGpuDeviceContext"/> 同为 Abstractions 中立桥。</para>
/// <para><b>异步策略</b>：<see cref="ReadbackToCpu"/> 为同步 COM/原生调用——D3D11/GL 纹理回读
/// 无真实 I/O await。实现保持同步，不补 async（补即伪异步）。</para>
/// </remarks>
public interface IGpuTextureResource : IGpuFrameResource
{
    /// <summary>
    /// 原生 GPU 纹理句柄（如 ID3D11Texture2D* 的 COM 指针）。
    /// 供渲染器直接 GPU 拷贝（零拷贝路径），无需 CPU 回读。
    /// </summary>
    /// <remarks>
    /// 调用方负责确保使用期间资源不被释放（如渲染器持锁或帧引用计数）。
    /// 句柄所有权归 <see cref="IFrameResource"/> 实现的 <see cref="IDisposable.Dispose"/> 管理。
    /// </remarks>
    IntPtr NativeTextureHandle { get; }

    /// <summary>
    /// 子资源索引（纹理数组切片索引，非数组时为 0）。
    /// DXVA 硬解输出纹理数组时，需用此索引通过 CopySubresourceRegion 拷贝正确的切片。
    /// </summary>
    int SubresourceIndex { get; }

    /// <summary>
    /// 将 GPU 纹理回读到 CPU，返回紧凑 BGRA32 像素数据（供 Avalonia Skia 回退路径直接写入 WriteableBitmap）。
    /// 实现负责创建暂存纹理、拷贝、Map 读取，并按源格式转换为 BGRA32。
    /// </summary>
    /// <returns>CPU 回读结果（中立 <see cref="GpuTextureReadback"/>，由调用方 Dispose）。</returns>
    /// <exception cref="NotSupportedException">源纹理格式暂不支持回读时。</exception>
    GpuTextureReadback ReadbackToCpu();

    /// <summary>本纹理所属 GPU API（实现自报）。默认 Unknown 表示未自报，
    /// 消费方应走保守路径（CPU 回读），不得猜测。</summary>
    GPUApiType ApiType => GPUApiType.Unknown;

    /// <summary>
    /// 尝试导出中立出口描述符，供任意下游（自有渲染管线、推理、合成）导入。
    /// 默认返回 false 表示本实现不支持导出，下游应改走深拷贝或 ReadbackToCpu。
    /// </summary>
    /// <remarks>
    /// 成功时描述符内句柄与同步原语的存活期、释放责任按描述符字段语义表执行；
    /// 失败时实现必须在返回前释放已产生的一切原生句柄（含 LifetimeOwner）。
    /// 同步原生调用，无 I/O，保持同步。
    /// </remarks>
    bool TryExport(out FrameExportDescriptor descriptor)
    {
        descriptor = default;
        return false;
    }
}
