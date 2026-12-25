using LingFan.Media.Renderers.D3D11.Shaders;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace LingFan.Media.Renderers.D3D11;

/// <summary>
/// 写帧路径：帧类型路由、跨设备闸门、keyed mutex 取锁/释放与描述符产出。
/// </summary>
/// <remarks>
/// <para>路由分三支：GPU 纹理帧走零拷贝 shader、软帧走 CPU 上传 shader、其它类型交回调用方回退。
/// 两支最终都写进同一块共享纹理的 RTV，消费方只看到描述符，不关心来源。</para>
/// <para>失败即丢帧而非抛异常：管线线程上抛会打断整条链路，而单帧写不进去属可降级情形。
/// 唯一的例外是取消——那是优雅退出的信号，必须继续上抛。</para>
/// </remarks>
internal sealed partial class D3D11SharedSurfaceSource
{
    private bool TryWriteFrameCore(VideoFrame frame, out SharedGpuSurfaceDescriptor descriptor)
    {
        descriptor = default;
        if (_disposed)
            return false;
        if (frame.Resource is null)
            return false;

        // 路由：GPU 纹理帧（NV12/BGRA/RGBA）走零拷贝 shader 路径；
        // 软帧（SoftwareFrameResource）走 CPU 上传 shader 路径（仍 GPU 上屏，不回退 Skia）；
        // 其它类型交回调用方回退。
        ID3D11Texture2D? srcGpu = null;
        int w, h;
        PixelFormat fmt;
        int subresource = 0;

        if (frame.Resource is IGpuTextureResource gpu)
        {
            // 零句柄 = 本帧没有可采样的原生纹理（互操作纹理按帧注册、或生产者尚未就绪）。
            // 必须先判零再构造包装：以 IntPtr.Zero 构造 ID3D11Texture2D 后访问 Device 是原生访问冲突，
            // 托管 catch 拦不住（AV 不是托管异常），故在入口处就回退 Skia 软渲染。
            IntPtr nativeTexture = gpu.NativeTextureHandle;
            if (nativeTexture == IntPtr.Zero)
            {
                _logger.LogWarning("GPU 纹理帧未提供原生纹理句柄，跳过零拷贝（回退 Skia 软渲染）。");
                return false;
            }

            // 以同一 COM 指针构造 Vortice 包装（不 AddRef、不 Dispose，SafeHandle 持有引用，
            // 与解码后端 D3D11 帧资源 ReadbackToCpu 同源做法）。
            srcGpu = new ID3D11Texture2D(nativeTexture);
            w = gpu.Width;
            h = gpu.Height;
            fmt = gpu.Format;
            subresource = gpu.SubresourceIndex;

            // 同设备闸门：零拷贝要求源纹理与共享表面位于同一 D3D11 设备
            // （FFmpeg D3D11VA / MF DXVA 均经 IGpuDeviceContext 绑定同一共享设备）。
            // 异设备纹理回退 Skia（ReadbackToCpu），不做跨设备绑定。
            using var srcDevice = srcGpu.Device;
            if (srcDevice.NativePointer != _device.NativePointer)
            {
                _logger.LogTrace("解码器纹理位于不同 D3D11 设备，跳过零拷贝（回退 Skia 软渲染）。");
                return false;
            }
        }
        else if (frame.Resource is ISoftwareFrameResource sw)
        {
            w = sw.Width;
            h = sw.Height;
            fmt = sw.Format;
        }
        else
        {
            return false;
        }

        EnsureSharedTexture(w, h);
        if (_acquire is null || _release is null)
        {
            _logger.LogWarning("D3D11 共享纹理 keyed mutex 互操作不可用，跳过本帧。");
            return false;
        }

        // 生产者取锁（有限超时，超时=消费方未归还 -> 丢帧）。
        int hr = _acquire(_kmPtr, ProducerAcquireKey, AcquireTimeoutMs);
        if (hr != 0)
        {
            _logger.LogTrace("D3D11 共享表面 AcquireSync 未成功 hr=0x{HR:X}（跳过本帧）", (uint)hr);
            return false;
        }

        bool written = false;
        try
        {
            if (srcGpu is not null)
            {
                // flipY=true：D3D11 RTV 原点在左上，Avalonia Composition 合成器按 OpenGL 风格
                //（原点在左下）采样共享纹理，写入时预翻转 Y 才能保证最终正向。
                if (fmt is PixelFormat.NV12 or PixelFormat.P010)
                    _pipeline.PresentFromGpuTexture(srcGpu, subresource, w, h, _renderTargetView!, w, h, _scaleMode, flipY: true);
                else if (fmt is PixelFormat.BGRA32 or PixelFormat.RGBA32)
                    _pipeline.PresentFromBgraGpuTexture(srcGpu, subresource, w, h, fmt, _renderTargetView!, w, h, _scaleMode, flipY: true);
                else
                    return false; // 不支持的 GPU 格式 -> 交回回退
            }
            else // SoftwareFrameResource
            {
                _pipeline.Present((ISoftwareFrameResource)frame.Resource, _renderTargetView!, w, h, _scaleMode, flipY: true);
            }

            written = true;
        }
        finally
        {
            // 取锁成功才释放；以 ConsumerAcquireKey(=1) 释放，交还消费方。
            if (written)
                _release(_kmPtr, ProducerReleaseKey);
            else
                _release(_kmPtr, ProducerAcquireKey); // 未写入也须归还锁，避免死锁
        }

        descriptor = new SharedGpuSurfaceDescriptor(
            _sharedHandle,
            SharedGpuHandleKind.D3D11TextureGlobalSharedHandle,
            w, h,
            SharedGpuSurfaceFormat.B8G8R8A8UNorm,
            _version,
            SharedGpuSyncMode.KeyedMutex);
        return true;
    }
}
