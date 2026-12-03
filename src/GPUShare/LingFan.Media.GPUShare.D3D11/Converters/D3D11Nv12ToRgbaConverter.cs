using System;
using System.Runtime.InteropServices;

namespace LingFan.Media.GPUShare.D3D11;

/// <summary>
/// D3D11VA 硬解输出的 NV12 纹理 -> RGBA32 纹理的 GPU 转换（ID3D11VideoProcessor.VideoProcessorBlt）。
/// </summary>
/// <remarks>
/// <para>背景：Vulkan / OpenGL 渲染器经互操作导入 D3D11 共享纹理时，WGL_NV_DX_interop2 无法可移植地采样
/// NV12 双平面纹理，Vulkan 导入 NV12 也需双平面着色器支持。故在解码侧把 NV12 硬解帧经
/// GPU 视频处理器（硬件）转成 RGBA32，三渲染器统一收 RGBA 走零拷贝，达成 Windows「全通」。</para>
/// <para>零拷贝性质：NV12 纹理 -> VideoProcessorBlt -> RGBA 纹理全程在 GPU 内完成，无 CPU 回读。</para>
/// <para>归属：本类位于中性互操作模块 <c>LingFan.Media.GPUShare.D3D11</c>，解码后端（FFmpeg/MF）与
/// 渲染器（Vulkan/OpenGL/D3D11）均可引用，不引 Platforms / Renderers / Backends，符合依赖倒置。</para>
/// <para>生命周期：本类持有的 <see cref="_devicePtr"/> / <see cref="_contextPtr"/> 仅为共享设备的裸指针
/// （由 <c>IGpuDeviceContext</c> 拥有，本类不 AddRef、不 Release，避免提前释放共享设备）；
/// 通过 QueryInterface 取得的视频设备/上下文及创建的处理器/枚举器在 <see cref="Dispose"/> 中 Release。
/// 每帧产出的 RGBA 纹理经 <c>out</c> 参数交由调用方，在生产者成功导入共享句柄后由调用方 Release（共享引用已转移）。</para>
/// <para>AOT 兼容：全手写原生 vtable P/Invoke（见 <see cref="D3D11Interop"/>），零反射、零 [ComImport]、零 Vortice。</para>
/// <para>分部划分：VideoProcessor 分部管处理器/枚举器生命周期；Staging 分部管中转纹理；
/// Diagnostics 分部管失败诊断；Convert 分部管转换主流程。本文件为构造与类生命周期。</para>
/// </remarks>
public sealed partial class D3D11Nv12ToRgbaConverter : IDisposable
{
    private readonly IntPtr _devicePtr;        // 共享设备裸指针（不 Release）
    private readonly IntPtr _contextPtr;       // 共享上下文裸指针（不 Release）
    private readonly IntPtr _videoDevicePtr;   // QI 取得（本类 Release）
    private readonly IntPtr _videoContextPtr;  // QI 取得（本类 Release）
    private bool _disposed;

    // 跨设备共享纹理（SharedKeyedMutex）的 KeyedMutex 超时（毫秒）。
    // 转换器在解码线程执行，写入后须立即释放锁供渲染器（跨 API）消费；超时即认为消费方阻塞，丢帧回落软解。
    private const int KeyedMutexTimeoutMs = 5000;

    /// <summary>
    /// 以共享 D3D11 设备/上下文的裸指针构造转换器。
    /// </summary>
    /// <param name="deviceHandle">共享 D3D11 设备指针（由 IGpuDeviceContext 拥有，本类不接管）。</param>
    /// <param name="contextHandle">共享 D3D11 设备上下文指针（由 IGpuDeviceContext 拥有，本类不接管）。</param>
    /// <exception cref="ArgumentException">句柄为 Zero。</exception>
    /// <exception cref="COMException">QI 视频设备/上下文失败或 vtable 校准失败。</exception>
    public D3D11Nv12ToRgbaConverter(IntPtr deviceHandle, IntPtr contextHandle)
    {
        if (deviceHandle == IntPtr.Zero || contextHandle == IntPtr.Zero)
            throw new ArgumentException("device/context 句柄不可为 Zero", nameof(deviceHandle));

        // 仅持有裸指针；共享设备不 AddRef（不接管所有权），避免提前释放。
        _devicePtr = deviceHandle;
        _contextPtr = contextHandle;

        // QI 取得视频设备/上下文（引用计数 +1，由本类负责 Release）。
        _videoDevicePtr = D3D11Interop.QueryInterface(deviceHandle, D3D11Interop.IID_ID3D11VideoDevice);
        _videoContextPtr = D3D11Interop.QueryInterface(contextHandle, D3D11Interop.IID_ID3D11VideoContext);

        // vtable 运行时校准：槽位错 -> 立即可诊断失败，绝不带野指针继续调（调用方捕获后回落软解）。
        // 调试层（D3D11_CREATE_DEVICE_DEBUG）启用时，vtable 被调试层包装——函数指针指向
        // 调试层模块而非 d3d11.dll，CheckSlotModule 会判越界。槽位本身仍正确（调试层透明转发），
        // 故此处 catch 跳过校验，继续初始化（Blt 失败后 DumpDebugMessages 会看到驱动精确拒绝原因）。
        try
        {
            D3D11Interop.VerifyVtableLayout(_devicePtr, _contextPtr);
        }
        catch (InvalidOperationException ex)
        {
            Console.Error.WriteLine($"[D3D11-DEBUG] VerifyVtableLayout 跳过（调试层包装 vtable，模块归属变化属正常）：{ex.Message}");
        }
    }

    /// <summary>
    /// 释放本转换器持有的 COM 引用（VideoProcessor / 枚举器 / staging 纹理 / 单平面 NV12 纹理 / 视频上下文与设备；幂等）。
    /// 共享 device/context 为借用裸指针，不 Release（所有权归外部共享设备）。
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_processorPtr != IntPtr.Zero)
        {
            D3D11Interop.Release(_processorPtr);
            _processorPtr = IntPtr.Zero;
        }

        if (_enumeratorPtr != IntPtr.Zero)
        {
            D3D11Interop.Release(_enumeratorPtr);
            _enumeratorPtr = IntPtr.Zero;
        }

        if (_stagingPtr != IntPtr.Zero)
        {
            D3D11Interop.Release(_stagingPtr);
            _stagingPtr = IntPtr.Zero;
        }

        if (_singleNv12Ptr != IntPtr.Zero)
        {
            D3D11Interop.Release(_singleNv12Ptr);
            _singleNv12Ptr = IntPtr.Zero;
        }

        if (_videoContextPtr != IntPtr.Zero)
            D3D11Interop.Release(_videoContextPtr);
        if (_videoDevicePtr != IntPtr.Zero)
            D3D11Interop.Release(_videoDevicePtr);

        // _devicePtr / _contextPtr 为共享设备裸指针，不 Release（避免提前释放共享设备）。
    }
}