using System;

namespace LingFan.Media.Abstractions;

/// <summary>
/// 中立帧出口描述符（纯数据值对象）。描述一块可被任意下游（自有渲染管线、推理、合成）导入的帧资源。
/// 泛化共享表面描述符蓝本：保留源格式与色彩快照（不做 RGBA 收敛），可携带寿命钉扎与逐平面布局。
/// </summary>
/// <param name="Handle">平台共享句柄（含义由 <paramref name="Kind"/> 决定）。</param>
/// <param name="Kind">句柄类型。</param>
/// <param name="Width">帧宽度（像素）。</param>
/// <param name="Height">帧高度（像素）。</param>
/// <param name="Version">资源版本号；生产者每次重建底层资源时递增，消费方据此丢弃缓存重新导入。</param>
/// <param name="Format">源像素格式（保留源格式，不收敛为 RGBA）。</param>
/// <param name="ColorInfo">源色彩快照（可为 null）；消费方据此做色彩转换，不得虚报。</param>
/// <param name="RotationDegrees">显示旋转（度，0/90/180/270）；像素本身不旋转，消费端按此角度呈现。</param>
/// <param name="AccessMode">访问与释放责任模式。</param>
/// <param name="LifetimeOwner">寿命钉扎所有者（SharedReference 时携带）；下游用完 Dispose 它即还一份引用。</param>
/// <param name="SyncMode">跨设备同步模型。</param>
/// <param name="Semaphores">信号量对（Semaphores 模型）。</param>
/// <param name="ConsumerAcquireKey">keyed mutex 取锁键。</param>
/// <param name="ConsumerReleaseKey">keyed mutex 交还键。</param>
/// <remarks>
/// <para><b>字段语义表（按 Kind 分派，唯一约定）</b>：继承共享表面描述符的表，新增 LinuxDmaBufFd 行——
/// Handle=主 fd、PlaneFds/PlaneOffsets/PlanePitches 必填、DrmModifier/DrmFourcc 必填、MemorySize 按导入路径需要。
/// 表外原生字段保持 0；同一字段不得承载两种含义，消费方必须先看 Kind 再解引用。</para>
/// <para><b>句柄存活期</b>：AccessMode=ReadOnlyBorrow 时句柄归生产者，有效期至下一次导出或生产者释放，
/// 跨调用持有须自行 dup / CFRetain 并担责；AccessMode=SharedReference 时描述符携带 LifetimeOwner，
/// 下游用完 Dispose 它即还一份引用。</para>
/// <para><b>LifetimeOwner 转移语义</b>（与导入源同口径）：交出后调用方不得再释放；
/// 接收方消费失败必须在返回前 Dispose，成功则挂接到自身资源寿命。</para>
/// <para><b>出口=导入对称</b>：本描述符字段与 GpuFrameImportSource 一一对应，下游可一次映射为导入源喂给自有管线；
/// 契约层不提供转换方法（零实现），映射由消费侧一次分派完成。</para>
/// <para><b>同步访问协议（四步，每次访问动态执行）</b>：
/// 1 acquire——Semaphores 模型 wait ConsumerWaitHandle，KeyedMutex 模型以 ConsumerAcquireKey 取锁，None 模型须平台明确保证顺序；
/// 2 use——采样/拷贝/推理；
/// 3 signal——Semaphores 模型 signal ConsumerSignalHandle，KeyedMutex 模型以 ConsumerReleaseKey 交还（只 acquire 不 signal 会让生产者永久阻塞）；
/// 4 release——释放自己那份引用（SharedReference）或按借用约定归还。</para>
/// <para><b>引用计数与同步正交</b>：资源活着不等于 GPU 已写完；计数管 CPU 侧寿命，每次访问仍须走本协议。
/// 同步状态不固化进帧对象——描述符携带的是原语句柄（静态），wait/signal 是每次访问的动态动作。</para>
/// <para><b>与共享表面描述符的分工</b>：后者继续服务宿主 UI 合成器路径（RGBA 收敛、源持有句柄）；
/// 本类型面向任意下游（保留源格式与色彩、可携带寿命钉扎）。两型并存，后端按消费场景择一填充。</para>
/// <para><b>AOT 兼容</b>：readonly record struct，无反射、无装箱路径。</para>
/// </remarks>
public readonly record struct FrameExportDescriptor(
    nint Handle,
    SharedGpuHandleKind Kind,
    int Width,
    int Height,
    ulong Version,
    PixelFormat Format,
    VideoColorInfo? ColorInfo,
    int RotationDegrees,
    FrameAccessMode AccessMode,
    IDisposable? LifetimeOwner,
    SharedGpuSyncMode SyncMode,
    SharedGpuSemaphorePair? Semaphores,
    ulong ConsumerAcquireKey,
    ulong ConsumerReleaseKey)
{
    /// <summary>承载本帧的外部内存分配字节数（按导入路径需要填写）。</summary>
    public ulong MemorySize { get; init; }

    /// <summary>本帧在外部内存中的字节偏移。</summary>
    public ulong MemoryOffset { get; init; }

    /// <summary>原生图像句柄（含义由 Kind 唯一决定）。</summary>
    public nint NativeImage { get; init; }

    /// <summary>原生 VkDeviceMemory 句柄（仅相应 Kind 有效）。</summary>
    public nint NativeDeviceMemory { get; init; }

    /// <summary>图像实际布局（VkImageLayout 数值，须与真实布局一致）。</summary>
    public uint NativeImageLayout { get; init; }

    /// <summary>图像 VkFormat 数值。</summary>
    public uint NativeVkFormat { get; init; }

    /// <summary>图像当前所属队列族索引。</summary>
    public uint NativeQueueFamilyIndex { get; init; }

    /// <summary>图像 VkImageUsageFlags 数值。</summary>
    public uint NativeImageUsage { get; init; }

    /// <summary>图像 VkImageTiling 数值。</summary>
    public uint NativeImageTiling { get; init; }

    /// <summary>子资源索引（纹理数组切片，非数组为 0）。</summary>
    public int SubresourceIndex { get; init; }

    /// <summary>数组层数（缺省 1）。</summary>
    public int ArrayLayers { get; init; }

    /// <summary>DRM 格式修饰符（LinuxDmaBufFd 必填）。</summary>
    public ulong DrmModifier { get; init; }

    /// <summary>DRM fourcc（LinuxDmaBufFd 必填）。</summary>
    public int DrmFourcc { get; init; }

    /// <summary>平面数（CPU 多平面与 dma_buf 共用）。</summary>
    public int PlaneCount { get; init; }

    /// <summary>逐平面 fd（LinuxDmaBufFd 必填；失败出口须关闭全部已开启 fd）。</summary>
    public int[]? PlaneFds { get; init; }

    /// <summary>逐平面字节偏移。</summary>
    public uint[]? PlaneOffsets { get; init; }

    /// <summary>逐平面行步幅。</summary>
    public uint[]? PlanePitches { get; init; }

    /// <summary>句柄是否有效（非空且尺寸为正）；按 Kind 的完整必填判据见字段语义表。</summary>
    public bool IsValid => Handle != nint.Zero && Width > 0 && Height > 0;
}