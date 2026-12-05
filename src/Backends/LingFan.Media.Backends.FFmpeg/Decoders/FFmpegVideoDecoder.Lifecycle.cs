using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.FFmpeg.Interop;
using LingFan.Media.Backends.FFmpeg.Models;
using LingFan.Media.Backends.FFmpeg.SafeHandles;

namespace LingFan.Media.Backends.FFmpeg.Decoders;

// FFmpegVideoDecoder 的生命周期段（Reset/Dispose/DisposeAsync），部分类，由 FFmpegVideoDecoder.Core.cs 按职责拆分，编译期等价。
internal sealed partial class FFmpegVideoDecoder
{
    /// <inheritdoc/>
    public unsafe void Reset()
    {
        if (_codecContextHandle == null) return;

        // 先丢弃旧时间线的残留包/帧，避免混入新流造成参考帧错乱或 D3D11VA 硬件帧池枯竭。
        ClearPendingQueues();

        // 重播/seek 全量重建：D3D11VA/VP9 硬件解码器 EOF 排干后 avcodec_flush_buffers
        // 无法重新对齐新流首关键帧，须关闭旧 AVCodecContext 并复用原 settings 重建。
        // 释放顺序与 Dispose 同序：avcodec_free_context 先行（全程设备存活），
        // 再归还 _hwDeviceCtx 引用，最后 Initialize 重建；在途帧由克隆引用保活，归还后自动释放。
        // avcodec_free_context 会释放 ctx->extradata，其后必须清 _extradataBuffer，防止二次释放。
        try
        {
            _codecContextHandle.Dispose();
            _codecContextHandle = null;
            _initialized = false;
            _extradataBuffer = IntPtr.Zero;
            _hwDeviceCtx?.Dispose();
            _hwDeviceCtx = null;
            if (_bsfContext != null)
            {
                AVBSFContext* local = _bsfContext;
                _bsfContext = null;
                FF.av_bsf_free(&local);
            }

            // 复用原 settings 完整重建（重新分配 ctx + 挂共享 D3D11 设备 + 重建 BSF/extradata + open）
            Initialize(_lastCodec, _lastSettings!);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "视频解码器重播全量重建失败");
            throw;
        }

        _decodeDiagCount = 4; // 诊断：下一个 DecodeCore 输出前 4 帧打印 pts
        _logger.LogDebug("视频解码器已全量重建(重播/seek 复位)");
    }

    /// <inheritdoc/>
    public unsafe void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        // 收尾帧路径统计：硬解激活且 GPU 零拷贝帧 > 0 才表示零拷贝生效；
        // 硬解激活但 GPU=0 说明帧被下载回系统内存，须暴露而非静默。
        if (!_frameSummaryLogged)
        {
            _frameSummaryLogged = true;
            if (_gpuZeroCopyFrames > 0 || _cpuFallbackFrames > 0)
                _logger.LogInformation(
                    "[FFMPEG-FRAMEPATH] 解码帧路径统计：GPU零拷贝={Gpu} 帧 / CPU拷贝={Cpu} 帧 | 硬解激活={Hw} | 零拷贝生效={Verdict}",
                    _gpuZeroCopyFrames, _cpuFallbackFrames, IsHardwareAccelerated,
                    IsHardwareAccelerated && _gpuZeroCopyFrames > 0 ? "是" : "否(全程 CPU 帧)");
        }

        // 释放链踪迹（stderr 直写）：原生调用崩溃时，最后一条踪迹即崩溃子阶段。
        Console.Error.WriteLine("[DECODER-DISPOSE] 开始");
        ClearPendingQueues();
        Console.Error.WriteLine("[DECODER-DISPOSE] 待决队列已清");
        // 释放 NV12->RGBA 转换器（仅释放其内部 QI 的视频设备/上下文与处理器；共享设备包装不 Dispose）。
        _nv12ToRgbaConverter?.Dispose();
        _nv12ToRgbaConverter = null;
        Console.Error.WriteLine("[DECODER-DISPOSE] NV12转换器已释放");
        // 释放 ffmpeg 自有 D3D11 设备（与 Initialize 中创建配对）。转换器包装不 Dispose 该设备，
        // 故此处必须显式释放，否则 D3D11 设备泄漏。渲染器共享设备由渲染器工厂持有，此处不 Dispose。
        _vaOwnedContext?.Dispose();
        _vaOwnedContext = null;
        _vaOwnedDevice?.Dispose();
        _vaOwnedDevice = null;
        _vaDeviceHandle = IntPtr.Zero;
        _vaContextHandle = IntPtr.Zero;
        _vaDisplay = nint.Zero;
        Console.Error.WriteLine("[DECODER-DISPOSE] 自有D3D11设备已释放");
        // 先释放比特流过滤器（其内部 par_in->extradata 由 ffmpeg 分配器管理）
        if (_bsfContext != null)
        {
            AVBSFContext* local = _bsfContext;
            FF.av_bsf_free(&local);
            _bsfContext = null;
        }
        // extradata 由 avcodec_free_context 释放，此处仅清引用，不再释放。
        _extradataBuffer = IntPtr.Zero;
        Console.Error.WriteLine("[DECODER-DISPOSE] bsf/extradata 已释放");
        // avcodec_free_context 先行（内部 hwaccel uninit / 纹理池释放全程要求设备存活），
        // 自身持有的 hw_device_ctx 引用最后归还——先归还会让设备销毁交叠进内部释放链。
        _codecContextHandle?.Dispose();
        _codecContextHandle = null;
        _initialized = false;
        Console.Error.WriteLine("[DECODER-DISPOSE] codec context 已释放");
        _hwDeviceCtx?.Dispose();
        _hwDeviceCtx = null;
        Console.Error.WriteLine("[DECODER-DISPOSE] hw_device_ctx 已释放（Dispose 完成）");
    }

    /// <inheritdoc/>
    /// <remarks>接口契约：原生释放为快速同步操作。</remarks>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
