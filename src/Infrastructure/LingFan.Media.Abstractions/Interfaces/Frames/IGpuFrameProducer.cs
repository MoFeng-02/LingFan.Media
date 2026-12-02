namespace LingFan.Media.Abstractions;

/// <summary>
/// 解码原生输出类型，供 <see cref="IGpuFrameProducer"/> 判别如何导入为当前渲染器 GPU-API 纹理。
/// </summary>
public enum GpuFrameImportKind
{
    /// <summary>未知 / 不支持。</summary>
    Unknown = 0,

    /// <summary>Windows：ID3D11Texture2D 经 DXGI 共享句柄（HANDLE，legacy 或 NT）。</summary>
    D3D11SharedHandle,

    /// <summary>Linux：VAAPI / VDPAU / NVDEC surface 导出的 dma_buf 文件描述符（fd），跨 API 中性句柄。</summary>
    LinuxDmaBufFd,

    /// <summary>Android：AHardwareBuffer 指针。</summary>
    AndroidHardwareBuffer,

    /// <summary>Apple(macOS/iOS)：IOSurfaceRef。</summary>
    IOSurface,

    /// <summary>跨平台：Vulkan Video 解码产出的 VkImage，经 Vulkan 外部内存句柄（fd / HANDLE）导入，由 Vulkan 渲染器零拷贝消费。</summary>
    VulkanImage,
}

/// <summary>
/// 解码原生输出导入描述（中立，零外部引用）。
/// </summary>
/// <remarks>
/// 由解码后端填充：把其原生解码输出（D3D11 共享句柄 / Linux dma_buf / AHardwareBuffer / IOSurface）
/// 的句柄、尺寸与格式交给渲染器侧生产者，避免后端反向引用渲染器程序集。
/// </remarks>
public readonly struct GpuFrameImportSource
{
    /// <summary>显式无参构造函数（readonly struct 含字段初始值设定项所必需）。</summary>
    public GpuFrameImportSource() { }

    /// <summary>原生输出类型。</summary>
    public GpuFrameImportKind Kind { get; init; }

    /// <summary>原生共享句柄 / 指针（HANDLE / fd / AHardwareBuffer* / IOSurfaceRef），语义随 <see cref="Kind"/>。</summary>
    public nint Handle { get; init; }

    /// <summary>纹理宽度（像素）。</summary>
    public int Width { get; init; }

    /// <summary>纹理高度（像素）。</summary>
    public int Height { get; init; }

    /// <summary>像素格式（CPU 侧语义；生产者据此推导 GPU-API 纹理格式）。</summary>
    public PixelFormat Format { get; init; }

    /// <summary>子资源 / 切片索引（D3D11 纹理数组时为 <c>avFrame->data[1]</c>）。生产者导入整数组后，
    /// 出餐侧 Blit 据此选 <c>baseArrayLayer</c>。默认 0。</summary>
    public int SubresourceIndex { get; init; }

    /// <summary>导入纹理的数组层数（D3D11 纹理数组 = 切片总数）。生产者据此创建整数组 VkImage（单切片为 1）。
    /// 缺省 1：渐进式（非分层）H.264/H.265 常见 arrayLayers=1；D3D11VA 纹理数组>1 时必须填真实层数，否则外部内存导入校验失败回落软解。</summary>
    public int ArrayLayers { get; init; } = 1;

    // Linux VAAPI dma_buf 多平面描述（真实零拷贝，composed NV12 = 单 fd + 双平面）
    // 单 Handle（nint）仅承载主 fd，不足以表达 Y/UV 双平面的 offset/pitch/修饰符，
    // 故在此中性桥补逐平面视图；Windows D3D11 路径不读这些字段（保持向后兼容）。

    /// <summary>DRM 格式修饰符（全 64 位）。composed NV12 单对象共享。0 表示线性/未指定。</summary>
    public ulong DrmModifier { get; init; }

    /// <summary>DRM fourcc（如 <c>0x3231564E</c> = 'NV12'），供生产者选 EGL/Vulkan 平面格式。</summary>
    public int DrmFourcc { get; init; }

    /// <summary>平面数（NV12=2）。</summary>
    public int PlaneCount { get; init; }

    /// <summary>每平面 dma_buf fd（长度 = <see cref="PlaneCount"/>；composed NV12 两平面共享同一 fd）。</summary>
    public int[]? PlaneFds { get; init; }

    /// <summary>每平面在 fd 内的字节偏移（长度 = <see cref="PlaneCount"/>）。</summary>
    public uint[]? PlaneOffsets { get; init; }

    /// <summary>每平面的行字节步幅（长度 = <see cref="PlaneCount"/>）。</summary>
    public uint[]? PlanePitches { get; init; }

    /// <summary>
    /// 帧存储的寿命钉扎所有者（可选，中立 <see cref="IDisposable"/>）。
    /// Apple IOSurface 路径使用：解码池缓冲（CVPixelBuffer）须在整个 GPU 消费期间保持引用，
    /// 否则缓冲提前回池被解码器复写（撕裂/花屏）。
    /// </summary>
    /// <remarks>
    /// <para><b>所有权契约</b>：自 <see cref="IGpuFrameProducer.TryImport"/> 调用起转移给生产者——
    /// 导入失败时生产者必须在返回前 Dispose；导入成功时生产者把它挂接到产出纹理资源的寿命上
    /// （纹理 Dispose 时一并 Dispose）。调用方交出后不得再释放。</para>
    /// <para>不需要钉扎的路径（D3D11 共享句柄 / dma_buf / AHB）为 <see langword="null"/>，行为不变。</para>
    /// </remarks>
    public IDisposable? LifetimeOwner { get; init; }
}

/// <summary>
/// 中立 GPU 帧生产者桥：由渲染器程序集实现并注册为 Singleton，解码后端仅依赖此抽象。
/// </summary>
/// <remarks>
/// <para>解码器把其原生解码输出（D3D11 共享句柄 / Linux dma_buf / AHardwareBuffer / IOSurface）
/// 经本桥导入为当前渲染器 GPU-API 的纹理（<see cref="IGpuTextureResource"/>），实现零拷贝上屏。
/// 与 <see cref="IGpuDeviceContext"/> 同为 Abstractions 中立桥，严守依赖倒置——
/// 解码后端不反向引用渲染器程序集，亦不感知具体 GPU-API 绑定的创建细节（VkImage 创建由生产者完成）。</para>
/// <para><b>能力自报 + 行为副作用双判据（S_OK不等于被接受）</b>：<see cref="TryImport"/> 在扩展不可用、
/// 原生句柄无效或导入失败时返回 <see langword="false"/>，调用方须回落软件解码并计入 CPU 拷贝统计，
/// 绝不报"已就绪"假绿。</para>
/// <para><b>异步策略</b>：<see cref="TryImport"/> 为同步原生调用——GPU 纹理导入无 I/O await；
/// 实现保持同步，不补 async（补即伪异步）。</para>
/// <para><b>多注册匹配口径</b>：同 ApiType 有多个生产者注册时，消费方取注册序首个匹配（注册顺序即优先级）。</para>
/// </remarks>
public interface IGpuFrameProducer
{
    /// <summary>本生产者面向的 GPU API（须与激活渲染器一致，供解码器按 <see cref="IGpuDeviceContext.ApiType"/> 匹配）。</summary>
    GPUApiType ApiType { get; }

    /// <summary>
    /// 尝试将解码原生输出导入为本渲染器 GPU-API 纹理（零拷贝）。
    /// </summary>
    /// <param name="source">解码原生输出描述（句柄 / 尺寸 / 格式 / 切片）。</param>
    /// <param name="texture">成功时为本渲染器 GPU-API 纹理（<see cref="IGpuTextureResource"/>），调用方取得所有权；失败时 <see langword="null"/>。</param>
    /// <returns><see langword="true"/>=零拷贝导入成功；<see langword="false"/>=不可用，调用方回落软解。</returns>
    /// <remarks>
    /// <para>fd 所有权（Linux dma_buf）：返回 <see langword="false"/> 时生产者必须关闭 source 携带的全部已开启 fd
    /// （以 PlaneFds 为准，含 Handle）；返回 <see langword="true"/> 时 fd 由导入方消费后关闭（单一责任人，不做双保险）。</para>
    /// </remarks>
    bool TryImport(GpuFrameImportSource source, out IGpuTextureResource? texture);

    /// <summary>
    /// 预检：本生产者是否支持导入指定类型的解码原生输出（解码器据此决定是否启用对应零拷贝路径）。
    /// </summary>
    /// <remarks>
    /// <para><b>与 <see cref="TryImport"/> 的分工</b>：本方法是「路径启用前」的能力预检（如 Android 解码器
    /// 在 configure 到 ImageReader Surface 前判定 AHB 导入可行性），避免在注定失败的路径上消耗解码器
    /// 重建成本；<see cref="TryImport"/> 仍是运行时导入的行为判据（能力自报 + 行为副作用双判据，不假绿）。</para>
    /// <para>默认实现乐观返回 <see langword="true"/>（与既有消费方行为兼容：由 TryImport 运行时兜底）。</para>
    /// <para><b>对生产者的要求</b>：默认 <see langword="true"/> 只是兼容既有实现的过渡口径，<b>不是</b>
    /// 「全部类型都支持」的授权。新生产者必须按实际支持的 <see cref="GpuFrameImportKind"/> 覆写本方法；
    /// 不覆写即视为向解码器承诺「所有类型都能零拷贝导入」，解码器会据此启用注定失败的路径，
    /// 直到 TryImport 运行时返回 <see langword="false"/> 才回落——期间浪费的是解码器重建成本。</para>
    /// </remarks>
    /// <param name="kind">解码原生输出类型。</param>
    /// <returns><see langword="true"/>=支持导入该类型（可启用对应零拷贝路径）。</returns>
    bool IsImportSupported(GpuFrameImportKind kind) => true;

    /// <summary>
    /// 解码设备对齐提示（可选）：生产者声明「解码侧共享句柄应产自哪张 GPU」，供解码器在创建
    /// 自有解码设备前对齐适配器，使跨 API 导入落在同一 GPU 上。
    /// </summary>
    /// <remarks>
    /// <para><b>为什么需要它</b>：跨 GPU/跨厂商导入共享句柄会被驱动拒绝。多数渲染器可自由选卡
    /// （如 Vulkan 按 LUID 对齐到解码卡）；但有的渲染上下文被平台钉死在特定 GPU——典型是
    /// Windows WGL：GL 上下文绑定窗口所在显示器的 GPU，渲染器无法搬走。此时对齐方向必须反转：
    /// 解码设备向渲染上下文所在 GPU 靠拢。本属性就是该反向对齐的中立通道。</para>
    /// <para><b>语义</b>：返回 8 字节适配器 LUID（小端，与 DXGI_ADAPTER_DESC1.LUID 一致）表示
    /// 「建议解码设备落在该适配器」；返回 <see langword="null"/> 表示无对齐要求（解码器沿用自身选卡策略）。
    /// 提示是<b>建议而非强制</b>：解码器须先验证目标适配器具备所需解码能力，不具备时忽略提示并按自身策略回落。</para>
    /// <para><b>异步策略</b>：同步属性（纯查询或轻量原生调用，无 I/O await）。</para>
    /// <para>默认实现返回 <see langword="null"/>（无对齐要求，与既有生产者行为兼容）。</para>
    /// </remarks>
    byte[]? DecodeAdapterLuidHint => null;
}
