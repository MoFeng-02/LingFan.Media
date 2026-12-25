using System;
using LingFan.Media.Abstractions;
using LingFan.Media.GPUShare.Android;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Renderers.OpenGLES;

// OpenGLESRenderer 的呈现职责段（部分类，按职责拆分，编译期等价）。
// Attach/Detach 与生命周期在主文件。
public sealed partial class OpenGLESRenderer
{
    /// <inheritdoc />
    public void Present(VideoFrame frame)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(frame);

        lock (_gate)
        {
            if (_disposed) return; // 竞态兜底：Dispose 已在锁外置位，丢弃本帧避免触碰已释放上下文
            if (!_attached || _context is null || _shaderPipeline is null)
            {
                throw new InvalidOperationException("渲染器未附加渲染目标，无法 Present。");
            }

            _context.MakeCurrent();
            try
            {
                switch (frame.Resource)
                {
                    case ISoftwareFrameResource sw:
                        // 统一走 Shader 路径：GPU 缩放（frame->target）+ YUV->RGB / RGB 直通
                        _shaderPipeline.Present(sw, _attachedWidth, _attachedHeight, _scaleMode);
                        break;

                    case AndroidHardwareBufferFrameResource ahb:
                        // 硬解零拷贝路径：AHB 经 EGLImage 导入为普通 2D 纹理后直接采样，全程不经 CPU。
                        _shaderPipeline.PresentHardwareBuffer(
                            ahb.AhbHandle,
                            ahb.Width,
                            ahb.Height,
                            _attachedWidth,
                            _attachedHeight,
                            _scaleMode,
                            _context.PlatformDisplay,
                            frame.RotationDegrees);
                        _hardwareFrameCount++;
                        if (_logger?.IsEnabled(LogLevel.Debug) == true && _hardwareFrameCount % 120 == 1)
                        {
                            _logger?.LogDebug(
                                "[OPENGLES-AHB] 零拷贝上屏 {Count} 帧（{W}x{H} rot={Rot}°，画布 {DW}x{DH}）。",
                                _hardwareFrameCount, ahb.Width, ahb.Height, frame.RotationDegrees,
                                _attachedWidth, _attachedHeight);
                        }
                        break;

                    case IGpuTextureResource:
                        // 非 AHB 的 GPU 纹理（如 Vulkan/Skia 导入的纹理）需要工厂级共享上下文才能包装，
                        // GLES 侧无该上下文；Android 上真正会走的是上面的 AHB 分支。
                        throw new NotSupportedException(
                            "OpenGLES 渲染器不支持 IGpuTextureResource 零拷贝路径；" +
                            "Android 硬解请使用 AndroidHardwareBufferFrameResource（已支持）。");

                    default:
                        throw new NotSupportedException(
                            $"不支持的帧资源类型：{frame.Resource?.GetType().Name ?? "null"}。" +
                            "OpenGLES 渲染器支持 SoftwareFrameResource 与 AndroidHardwareBufferFrameResource。");
                }

                _context.SwapBuffers();
                _presentSeq++;

                // 新帧已提交，请求宿主下一拍上屏（Android TextureView 缺此步不会重绘）。
                _redrawRequest?.RequestRedraw();
            }
            finally
            {
                // GLES 上下文线程亲和：渲染完毕后解绑，交还上下文使 Detach/Dispose（主线程）可安全重新绑定。
                _context.ReleaseCurrent();
            }
        }
    }

    /// <inheritdoc />
    public void Clear()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_gate)
        {
            if (_disposed || !_attached || _context is null || _shaderPipeline is null) return;

            _context.MakeCurrent();
            try
            {
                _shaderPipeline.Clear(_attachedWidth, _attachedHeight);
                _context.SwapBuffers();
                // 清屏同样要触发宿主重绘，否则清屏结果不会上屏。
                _redrawRequest?.RequestRedraw();
            }
            finally
            {
                _context.ReleaseCurrent();
            }
        }
    }
}