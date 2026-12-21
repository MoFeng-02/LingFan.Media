using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.FFmpeg.Interop;
using LingFan.Media.Backends.FFmpeg.Models;
using LingFan.Media.Backends.FFmpeg.SafeHandles;

namespace LingFan.Media.Backends.FFmpeg.Decoders;

// FFmpegVideoDecoder 的 HwFrames 职责段（部分类，由 FFmpegVideoDecoder.cs 按职责拆分，编译期等价）。
// 字段与核心编排（ctor/Initialize/DecodeCore/FlushCore/Reset/Dispose）在主文件；硬解/软帧路径与平台初始化。
internal sealed partial class FFmpegVideoDecoder
{
    // D3D11VA 硬解表面的像素格式（NV12 / P010）：首次读取后缓存（同一解码会话的表面格式恒定）。
    private PixelFormat? _d3d11SurfaceFormat;

    /// <summary>读取 D3D11VA 硬解纹理的像素格式（NV12 / P010）；格式不可识别或不受支持时返回 <see langword="null"/>。</summary>
    /// <remarks>
    /// 10-bit 内容的 D3D11VA 表面是 P010，8-bit 是 NV12；两者都由渲染器与转换器按各自位深走 GPU 路径。
    /// 返回 <see langword="null"/> 时调用方回落 CPU 传输（仅作回退）。
    /// </remarks>
    /// <param name="texturePtr">D3D11VA 输出的 ID3D11Texture2D COM 指针（只读查询，不改变引用计数）。</param>
    /// <returns>表面像素格式；不可识别或不受支持时为 <see langword="null"/>。</returns>
    private PixelFormat? GetD3D11SurfaceFormat(IntPtr texturePtr)
    {
        if (_d3d11SurfaceFormat.HasValue) return _d3d11SurfaceFormat;

        PixelFormat? format = null;
        try
        {
            var desc = LingFan.Media.GPUShare.D3D11.D3D11Interop.GetTexture2DDesc(texturePtr);
            if (desc.Format == LingFan.Media.GPUShare.D3D11.D3D11Interop.FormatNv12)
                format = PixelFormat.NV12;
            else if (desc.Format == LingFan.Media.GPUShare.D3D11.D3D11Interop.FormatP010)
                format = PixelFormat.P010;
        }
        catch
        {
            format = null; // 读不到描述时按不可用处理
        }

        _d3d11SurfaceFormat = format;
        if (format is null)
            _logger.LogWarning("D3D11VA 硬解表面格式不可识别或不受支持，本次会话回落 CPU 传输（仍为硬解）。");
        return format;
    }

    /// <summary>
    /// av_frame_clone 引用计数共享原生 buffer，避免整帧拷贝。
    /// </summary>
    /// <param name="avFrame">已解码的源 AVFrame（仅读取，不释放）。</param>
    /// <param name="width">帧宽度（像素）。</param>
    /// <param name="height">帧高度（像素）。</param>
    /// <param name="format">像素格式。</param>
    /// <returns>零拷贝资源；克隆失败（非引用计数帧/内存不足/异常布局）返回 null 由调用方回退拷贝。</returns>
    private static unsafe SoftwareFrameResource? TryCreateZeroCopyResource(
        AVFrame* avFrame, int width, int height, PixelFormat format)
    {
        if (width <= 0 || height <= 0)
            return null; // 异常尺寸交由拷贝路径统一报错

        // av_frame_clone = av_frame_alloc + av_frame_ref：共享所有 buf（引用计数 +1），不拷贝像素
        AVFrame* clone = FF.av_frame_clone(avFrame);
        if (clone == null)
            return null;

        var owner = new SafeAVFrameHandle((IntPtr)clone);

        int stride = clone->linesize[0];
        if (stride <= 0 || clone->data[0] == IntPtr.Zero)
        {
            // 负 stride（自底向上布局）或空数据：不支持零拷贝，释放克隆回退
            owner.Dispose();
            return null;
        }

        // packed 4 字节格式：精确长度 = stride*(height-1) + 行有效载荷，绝不越界读取
        int rowPayload = width * 4;
        int length = stride * (height - 1) + rowPayload;
        var memory = new NativeBufferMemoryManager((IntPtr)clone->data[0], length).Memory;
        return new SoftwareFrameResource(width, height, format, memory, stride, owner);
    }

    /// <summary>
    /// 从 D3D11VA 硬解输出的 AVFrame 创建 VideoFrame（零拷贝 GPU 纹理路径）。
    /// </summary>
    /// <remarks>
    /// <para>D3D11VA 帧布局：data[0] = ID3D11Texture2D*（纹理数组），data[1] = 纹理数组索引。</para>
    /// <para>输出 PixelFormat.NV12（D3D11VA 标准输出格式）。</para>
    /// <para><b>切片保活</b>：必须 <c>av_frame_clone</c> 持有 <c>buf[0]</c> 引用，
    /// 否则调用方 <c>DecodeCore</c> 的 <c>finally { av_frame_free }</c> 会让切片立即回池，
    /// 解码器随后把新图像写进同一切片，渲染时拷到的就是错帧（画面抽帧后跳场景）。
    /// 与软解 BGRA 零拷贝路径、MediaCodec 表面路径保持同一所有权模型。</para>
    /// <para>同步操作（hot 路径）：av_frame_clone（仅引用计数，不拷贝像素）+ COM AddRef + 对象构造，无 I/O。</para>
    /// </remarks>
    private unsafe VideoFrame CreateHardwareFrameFromAVFrame(AVFrame* avFrame)
    {
        int width = avFrame->width;
        int height = avFrame->height;

        // pts 权威链：frame->pts 缺席（NOPTS）时回退 best_effort_timestamp（FFmpeg 解码侧到达时间戳，
        // 与 ffplay 同款兜底）；两者皆缺才置零。hwaccel 个别路径存在 pts 缺席场景，兜底防全帧零时戳。
        long framePts = avFrame->pts != FF.AV_NOPTS_VALUE ? avFrame->pts : avFrame->best_effort_timestamp;
        TimeSpan timestamp = framePts != FF.AV_NOPTS_VALUE
            ? TimeSpan.FromTicks((long)(framePts * _tbSeconds * TimeSpan.TicksPerSecond))
            : TimeSpan.Zero;
        TimeSpan duration = avFrame->duration > 0
            ? TimeSpan.FromTicks((long)(avFrame->duration * _tbSeconds * TimeSpan.TicksPerSecond))
            : TimeSpan.Zero;
        bool keyFrame = (avFrame->flags & FF.AV_FRAME_FLAG_KEY) != 0;

        // GPU 零拷贝：D3D11VA 纹理 -> DXGI 共享句柄 -> 渲染器生产者（Vulkan/OpenGL）导入为 GPU 纹理上屏。
        if (_gpuImportMode && _gpuProducer is not null)
            return CreateGpuImportFrame(avFrame, width, height, timestamp, duration, keyFrame);

        // D3D11 零拷贝（默认 D3D11 渲染器路径）
        // D3D11VA 帧：data[0] = ID3D11Texture2D*，data[1] = 纹理数组索引
        IntPtr texturePtr = (IntPtr)avFrame->data[0];
        int subresourceIndex = (int)(IntPtr)avFrame->data[1];

        if (texturePtr == IntPtr.Zero)
            throw new InvalidOperationException("D3D11VA 帧纹理指针为空");

        // 表面格式（NV12 / P010）由纹理自报；不可识别时回落 CPU 传输（仅作回退）。
        PixelFormat? surfaceFormat = GetD3D11SurfaceFormat(texturePtr);
        if (surfaceFormat is null)
            return TransferHardwareFrameToCpu(avFrame);

        // 切片保活：av_frame_clone = av_frame_alloc + av_frame_ref，对 buf[0]（池内切片）引用计数 +1。
        //    不拷贝任何显存，纯引用计数操作，零拷贝语义不变。
        AVFrame* clone = FF.av_frame_clone(avFrame);
        if (clone == null)
            throw new InvalidOperationException("av_frame_clone 失败（D3D11VA 硬解帧，内存不足）");

        var frameOwner = new SafeAVFrameHandle((IntPtr)clone);

        // 表面格式随帧透传（NV12 / P010），渲染器按位深选择平面纹理与采样路径
        // （构造失败时由构造函数负责释放 frameOwner，不泄漏）
        var resource = new D3D11HardwareFrameResource(
            texturePtr, width, height, surfaceFormat.Value, subresourceIndex, frameOwner);

        var frame = _framePool?.Rent() ?? new VideoFrame();
        frame.Reset(width, height, surfaceFormat.Value, resource, timestamp, duration: duration, keyFrame);
        System.Threading.Interlocked.Increment(ref _gpuZeroCopyFrames);
        return frame;
    }

    /// <summary>
    /// GPU 零拷贝帧创建：把 D3D11VA 硬解纹理经 DXGI 共享句柄导入为渲染器 GPU 纹理（<see cref="IGpuTextureResource"/>）。
    /// </summary>
    /// <remarks>
    /// <para>解码侧先经 GPUShare.D3D11 的 D3D11Nv12ToRgbaConverter 把 NV12 硬解帧 GPU 转 BGRA32
    /// （VideoProcessorBlt，无 CPU 回读），再以 DXGI 共享 NT 句柄交给渲染器生产者导入；三渲染器统一收 BGRA 走零拷贝。
    /// 单纹理、ArrayLayers=1（转换器产出即 B8G8R8A8_UNORM 单平面，帧外壳与导入源按真实格式自报 BGRA32）。</para>
    /// <para>导入失败（扩展不可用 / 句柄无效 / 切片不兼容）-> 回落 CPU 传输（<see cref="TransferHardwareFrameToCpu"/>），
    /// 计入 CPU 拷贝计数，绝不误报「零拷贝已生效」（导入成功与否以行为副作用为准）。</para>
    /// </remarks>
    private unsafe VideoFrame CreateGpuImportFrame(
        AVFrame* avFrame, int width, int height, TimeSpan timestamp, TimeSpan duration, bool keyFrame)
    {
        IntPtr texturePtr = (IntPtr)avFrame->data[0];
        int subresourceIndex = (int)(IntPtr)avFrame->data[1];

        // 解码侧零拷贝统一路径：ffmpeg 双平面硬解帧（NV12 / P010）经 VideoProcessorBlt 转 BGRA32（B8G8R8A8_UNORM），
        // 导出共享 BGRA 句柄由生产者（Vulkan/GL/D3D11）导入零拷贝（全程 GPU 内、无 CPU 回读）。
        // 转换器按源纹理格式自报位深；转换被拒时回落 CPU 传输（仅作回退）。
        if (texturePtr != IntPtr.Zero && _nv12ToRgbaConverter is not null)
        {
            try
            {
                if (_nv12ToRgbaConverter.TryConvert(texturePtr, subresourceIndex, width, height,
                        out var rgbaHandle, out var rgbaTexture, out var convertFailure)
                    && rgbaTexture != IntPtr.Zero)
                {
                    var source = new GpuFrameImportSource
                    {
                        Kind = GpuFrameImportKind.D3D11SharedHandle,
                        Handle = rgbaHandle,
                        Width = width,
                        Height = height,
                        Format = PixelFormat.BGRA32,
                        SubresourceIndex = 0,
                        ArrayLayers = 1,
                    };
                    // 把共享句柄交给生产者：TryImport 调用即把 rgbaHandle 所有权转移给生产者；
                    // 无论导入成功或失败，生产者均负责 CloseHandle，本解码器不关，避免双关。
                    if (_gpuProducer!.TryImport(source, out var tex) && tex is not null)
                    {
                        // 共享引用已转移给渲染器；释放解码侧 RGBA 纹理裸指针（底层资源由共享句柄保活）。
                        Marshal.Release(rgbaTexture);
                        var frame = _framePool?.Rent() ?? new VideoFrame();
                        frame.Reset(width, height, PixelFormat.BGRA32, tex, timestamp, duration, keyFrame);
                        System.Threading.Interlocked.Increment(ref _gpuZeroCopyFrames);
                        return frame;
                    }

                    _logger.LogWarning(
                        "GPU 零拷贝导入未接受（S_OK≠被接受：行为副作用未成立），本帧回落 CPU 传输。");
                    Marshal.Release(rgbaTexture);
                }
                else
                {
                    // 仅首帧打印完整异常（失败步骤 + HRESULT），后续帧静默避免刷屏；重播时标志已重置。
                    if (!_nv12ConvertFailureLogged)
                    {
                        _nv12ConvertFailureLogged = true;
                        _logger.LogWarning(convertFailure,
                            "NV12→RGBA GPU 转换未成功（{Step}），本帧回落 CPU 传输。",
                            convertFailure is null ? "未知" : convertFailure.GetType().Name);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "GPU 零拷贝转换/导入异常（S_OK≠被接受），本帧回落 CPU 传输。");
            }
        }

        // 回落：硬解帧 -> CPU（av_hwframe_transfer_data）；CPU 拷贝计数由 TransferHardwareFrameToCpu 内部计入。
        return TransferHardwareFrameToCpu(avFrame);
    }

    /// <summary>
    /// GPU 零拷贝导入失败时的稳健回落：把 D3D11VA 硬解帧经 <c>av_hwframe_transfer_data</c> 传输到 CPU 像素帧。
    /// </summary>
    /// <remarks>同步原生调用（无 I/O），属于 CPU 拷贝路径；NV12 走 CreateCopyResource 拷贝，释放临时帧安全。</remarks>
    private unsafe VideoFrame TransferHardwareFrameToCpu(AVFrame* avFrame)
    {
        AVFrame* sw = FF.av_frame_alloc();
        if (sw == null)
            throw new InvalidOperationException("av_frame_alloc 失败（GPU 零拷贝回落 CPU）");
        // av_hwframe_transfer_data 的 D3D11VA 传输实现只拷像素、不透传元数据（dst 为裸分配帧）——
        // 必须手动透传源帧 pts，否则回落帧 pts=0，全部被判落后丢弃，呈现冻结。
        // 帧属性是否被复制取决于 hwcontext 实现（VAAPI/DXVA2 等会调用 av_frame_copy_props；D3D11VA 不会）。
        sw->pts = avFrame->pts;
        try
        {
            int ret = FF.av_hwframe_transfer_data(sw, avFrame, 0);
            if (ret < 0)
                throw new InvalidOperationException($"av_hwframe_transfer_data 失败: {GetErrorString(ret)}");
            // 传输后再次对齐：不同 hwcontext 实现对 dst 元数据的处理不一（有的复制源帧属性、有的不触碰），
            // pts 一律以源帧为唯一权威（幂等透传）。
            sw->pts = avFrame->pts;
            return CreateVideoFrameFromAVFrame(sw);
        }
        finally
        {
            FF.av_frame_free(&sw);
        }
    }

    /// <summary>
    /// 从 VAAPI 硬解输出的 AVFrame 创建 VideoFrame（Linux 真实零拷贝 GPU 纹理路径）。
    /// </summary>
    /// <remarks>
    /// <para>VAAPI 帧布局：<c>data[3]</c> = VASurfaceID（uint）。经 <see cref="IVaApiExport"/> 把 VA Surface
    /// 导出为 dma_buf（DRM_PRIME_2 / composed NV12 单 fd 双平面），再经匹配的渲染器生产者
    /// （GL/Vulkan）导入为 GPU 纹理上屏（零 CPU 回读）。</para>
    /// <para>切片保活：av_frame_clone 持有 VA Surface 引用，解码器 DecodeCore 的 finally 会 av_frame_free 原帧；
    /// dma_buf 导出后由 EGL/Vulkan 纹理持有独立引用，surface 回收安全。</para>
    /// <para>无匹配生产者 / 导出或导入失败 -> 回落 av_hwframe_transfer_data CPU 传输（仍属硬解，仅非零拷贝），计入 CPU 拷贝。</para>
    /// </remarks>
    private unsafe VideoFrame CreateVaApiFrame(AVFrame* avFrame)
    {
        int width = avFrame->width;
        int height = avFrame->height;

        // pts 权威链：frame->pts 缺席（NOPTS）时回退 best_effort_timestamp（FFmpeg 解码侧到达时间戳，
        // 与 ffplay 同款兜底）；两者皆缺才置零。hwaccel 个别路径存在 pts 缺席场景，兜底防全帧零时戳。
        long framePts = avFrame->pts != FF.AV_NOPTS_VALUE ? avFrame->pts : avFrame->best_effort_timestamp;
        TimeSpan timestamp = framePts != FF.AV_NOPTS_VALUE
            ? TimeSpan.FromTicks((long)(framePts * _tbSeconds * TimeSpan.TicksPerSecond))
            : TimeSpan.Zero;
        TimeSpan duration = avFrame->duration > 0
            ? TimeSpan.FromTicks((long)(avFrame->duration * _tbSeconds * TimeSpan.TicksPerSecond))
            : TimeSpan.Zero;
        bool keyFrame = (avFrame->flags & FF.AV_FRAME_FLAG_KEY) != 0;

        // 未初始化 VAAPI / 无导出能力 -> 硬解帧回读 CPU（仍属硬解，仅非零拷贝）
        if (_vaDisplay == nint.Zero || _vaApiExport is null)
            return TransferHardwareFrameToCpu(avFrame);

        uint surfaceId = (uint)(nint)avFrame->data[3]; // VASurfaceID

        // 克隆帧保活 surface（原帧将在 DecodeCore finally 被 av_frame_free）
        AVFrame* clone = FF.av_frame_clone(avFrame);
        if (clone == null)
            return TransferHardwareFrameToCpu(avFrame);

        var frameOwner = new SafeAVFrameHandle((nint)clone);
        // 零拷贝成功时克隆帧所有权随纹理转移，finally 不得再释放。
        bool ownerTransferred = false;
        try
        {
            // VAAPI 零拷贝会话级锁定：首次导出/导入失败即判定「本环境零拷贝不可用」（如 Xvfb/llvmpipe
            // 无法导入 GPU dma_buf），后续帧直接 CPU 传输——逐帧重试导出+导入只空耗并刷屏。
            if (!_vaZeroCopyUnavailable
                && _vaApiExport.TryExportSurfaceToDmaBuf(_vaDisplay, surfaceId, out var desc) && desc is not null)
            {
                // 导出成功即取得 fd 所有权：此后凡不调用 TryImport 的出口，都由本方法关闭全部 fd（单一责任人）。
                if (_gpuProducer is null)
                {
                    CloseExportedFds(desc);
                    _vaZeroCopyUnavailable = true;
                    _logger.LogWarning("VAAPI 零拷贝无匹配 GPU 生产者，本次会话回落 CPU 传输（仍为硬解）。");
                    return TransferHardwareFrameToCpu(clone);
                }

                if (!TryResolveZeroCopyFormat(desc, out PixelFormat importFormat, out string? rejectReason))
                {
                    // 生产者只按 NV12 / P010 双平面语义导入：其它 fourcc 的平面布局不同，
                    // 导入可能被驱动接受而像素语义错误，必须在此 fail-closed 回落 CPU 传输。
                    CloseExportedFds(desc);
                    _vaZeroCopyUnavailable = true;
                    _logger.LogWarning(
                        "VAAPI dma_buf 布局不可零拷贝导入（{Reason}），本次会话回落 CPU 传输（仍为硬解）。",
                        rejectReason);
                    return TransferHardwareFrameToCpu(clone);
                }

                var source = new GpuFrameImportSource
                {
                    Kind = GpuFrameImportKind.LinuxDmaBufFd,
                    Handle = (nint)desc.ObjectFds![0],
                    Width = width,
                    Height = height,
                    Format = importFormat,
                    DrmModifier = desc.Modifier,
                    DrmFourcc = (int)desc.DrmFourcc,
                    PlaneCount = desc.PlaneOffsets!.Length,
                    PlaneFds = desc.ObjectFds,
                    PlaneOffsets = desc.PlaneOffsets,
                    PlanePitches = desc.PlanePitches,
                    SubresourceIndex = 0,
                    ArrayLayers = 1,
                    // 寿命钉扎：dma_buf 导出只交出缓冲引用，不复制像素；EGLImage/GL 纹理采样的
                    // 仍是 VA surface 的底层内存。克隆帧一旦释放，VA surface 立刻回池并被后续解码
                    // 覆写，纹理便读到「正在被写入」的像素——表现为画面在若干个已解码帧之间来回闪。
                    // 故克隆帧必须活到纹理 Dispose，由生产者挂接纹理寿命（契约见 GpuFrameImportSource）。
                    LifetimeOwner = frameOwner,
                };
                // 所有权契约：自调用 TryImport 起转移给生产者——失败时生产者负责释放，
                // 成功时挂接纹理寿命。故此处先置位，finally 只在「从未调用 TryImport」时释放。
                ownerTransferred = true;
                if (_gpuProducer.TryImport(source, out var tex) && tex is not null)
                {
                    var frame = _framePool?.Rent() ?? new VideoFrame();
                    frame.Reset(width, height, importFormat, tex, timestamp, duration, keyFrame);
                    System.Threading.Interlocked.Increment(ref _gpuZeroCopyFrames);
                    return frame;
                }
                // 导入被拒：生产者已按契约释放 LifetimeOwner（clone 引用已归还），clone 不可再用；
                // 回落须基于仍存活的源帧 avFrame 重新传输（其寿命由 DecodeCore 的 finally 管理）。
                _vaZeroCopyUnavailable = true;
                _logger.LogWarning("VAAPI dma_buf 导入未接受（S_OK≠被接受），本次会话回落 CPU 传输（零拷贝已锁定关闭）。");
                return TransferHardwareFrameToCpu(avFrame);
            }
            else if (!_vaZeroCopyUnavailable)
            {
                _vaZeroCopyUnavailable = true;
                _logger.LogWarning("VAAPI 表面导出 dma_buf 失败，本次会话回落 CPU 传输（零拷贝已锁定关闭）。");
            }

            // 回落 CPU 传输（硬解帧 -> CPU 像素帧）；TransferHardwareFrameToCpu 内部计入 CPU 拷贝。
            return TransferHardwareFrameToCpu(clone);
        }
        catch (Exception ex)
        {
            _vaZeroCopyUnavailable = true;
            _logger.LogWarning(ex, "VAAPI 零拷贝导出/导入异常，本次会话回落 CPU 传输（零拷贝已锁定关闭）。");
            // clone 可能已在失败出口被生产者释放（所有权已转移），回落一律以仍存活的 avFrame 为准。
            return TransferHardwareFrameToCpu(avFrame);
        }
        finally
        {
            // 未转移所有权才在此释放克隆帧（av_frame_free）；零拷贝成功时由纹理 Dispose 释放。
            if (!ownerTransferred)
                frameOwner.Dispose();
        }
    }

    /// <summary>
    /// 判定本次导出的 dma_buf 能否零拷贝导入，并给出对应的像素格式（fail-closed 判据）。
    /// </summary>
    /// <remarks>
    /// <para>生产者按双平面语义导入：NV12（Y 作 R8、UV 作 GR88）与 P010（Y 作 R16、UV 作 GR16；
    /// Vulkan 为对应双平面图像格式）。导出为其它 fourcc 时平面布局不同，驱动可能接受导入而采样结果
    /// 语义错误，故此处显式拒绝，由调用方回落 CPU 传输（仍为硬解）。</para>
    /// </remarks>
    /// <param name="desc">本次导出的 dma_buf 描述符。</param>
    /// <param name="format">可导入时为本次导出的像素格式（NV12 / P010）。</param>
    /// <param name="reason">拒绝原因（可导入时为 <see langword="null"/>），供日志诊断。</param>
    /// <returns><see langword="true"/>=布局可零拷贝导入；<see langword="false"/>=须回落 CPU 传输。</returns>
    private static bool TryResolveZeroCopyFormat(VaApiDmaBufDescriptor desc, out PixelFormat format, out string? reason)
    {
        const uint DrmFourccNv12 = 0x3231564E; // DRM_FORMAT_NV12
        const uint DrmFourccP010 = 0x30313050; // DRM_FORMAT_P010
        uint bytesPerSample;
        if (desc.DrmFourcc == DrmFourccNv12)
        {
            format = PixelFormat.NV12;
            bytesPerSample = 1;
        }
        else if (desc.DrmFourcc == DrmFourccP010)
        {
            format = PixelFormat.P010;
            bytesPerSample = 2;
        }
        else
        {
            format = PixelFormat.NV12;
            reason = $"fourcc=0x{desc.DrmFourcc:X8} 非 NV12/P010";
            return false;
        }

        if (desc.LayerCount != 1 || desc.ObjectFds is not { Length: 1 })
        {
            reason = $"层数={desc.LayerCount} 对象数={desc.ObjectFds?.Length ?? 0} 非 composed 单 fd";
            return false;
        }
        if (desc.PlaneOffsets is not { Length: >= 2 } || desc.PlanePitches is not { Length: >= 2 })
        {
            reason = "平面数不足 2";
            return false;
        }
        if (desc.PlaneObjectIndices is { Length: >= 2 } planeObjects && (planeObjects[0] != 0 || planeObjects[1] != 0))
        {
            reason = "两平面未共享同一对象";
            return false;
        }
        // 行字节数：Y 平面 = 宽 × 每样本字节；UV 平面 = 宽/2 个色度对 × 2 分量 × 每样本字节 = 宽 × 每样本字节。
        uint rowBytes = (uint)desc.Width * bytesPerSample;
        if (desc.PlanePitches[0] < rowBytes || desc.PlanePitches[1] < rowBytes)
        {
            reason = $"平面步幅 {desc.PlanePitches[0]}/{desc.PlanePitches[1]} 小于行字节数 {rowBytes}";
            return false;
        }
        reason = null;
        return true;
    }

    /// <summary>关闭一次导出产生的全部 dma_buf fd（不调用 TryImport 的出口必须调用，防 fd 泄漏）。</summary>
    /// <param name="desc">本次导出的 dma_buf 描述符（其 fd 所有权在导出后归调用方）。</param>
    private static void CloseExportedFds(VaApiDmaBufDescriptor desc)
    {
        if (desc.ObjectFds is null) return;
        foreach (int fd in desc.ObjectFds)
            if (fd >= 0) _ = close(fd);
    }

    [LibraryImport("libc")]
    private static partial int close(int fd);

    /// <summary>
    /// 从 MediaCodec 表面模式输出的 AVFrame 创建 VideoFrame（零拷贝送显路径）。
    /// </summary>
    /// <remarks>
    /// <para>MediaCodec 表面帧布局：<c>data[3]</c> = <c>AVMediaCodecBuffer*</c>，像素驻留 GPU 不可 CPU 访问。</para>
    /// <para>经 <c>av_frame_clone</c>（引用计数）保活缓冲——外层 DecodeCore 的 av_frame_free 不影响克隆帧。</para>
    /// <para>渲染层匹配 <see cref="MediaCodecFrameResource"/> 后调用其 Render() 送显。</para>
    /// <para>同步操作（hot 路径）：引用计数克隆 + 对象构造，无 I/O。</para>
    /// </remarks>
    private unsafe VideoFrame CreateMediaCodecSurfaceFrame(AVFrame* avFrame)
    {
        int width = avFrame->width;
        int height = avFrame->height;

        // 克隆帧（共享引用计数缓冲）保活 AVMediaCodecBuffer
        AVFrame* clone = FF.av_frame_clone(avFrame);
        if (clone == null)
            throw new InvalidOperationException("av_frame_clone 失败（MediaCodec 表面帧，内存不足）");

        var frameOwner = new SafeAVFrameHandle((IntPtr)clone);
        IntPtr mcBuffer = (IntPtr)clone->data[3]; // AVMediaCodecBuffer*
        if (mcBuffer == IntPtr.Zero)
        {
            frameOwner.Dispose();
            throw new InvalidOperationException("MediaCodec 表面帧 data[3] (AVMediaCodecBuffer) 为空");
        }

        var resource = new MediaCodecFrameResource(mcBuffer, width, height, frameOwner);

        // pts 权威链：frame->pts 缺席（NOPTS）时回退 best_effort_timestamp（FFmpeg 解码侧到达时间戳，
        // 与 ffplay 同款兜底）；两者皆缺才置零。hwaccel 个别路径存在 pts 缺席场景，兜底防全帧零时戳。
        long framePts = avFrame->pts != FF.AV_NOPTS_VALUE ? avFrame->pts : avFrame->best_effort_timestamp;
        TimeSpan timestamp = framePts != FF.AV_NOPTS_VALUE
            ? TimeSpan.FromTicks((long)(framePts * _tbSeconds * TimeSpan.TicksPerSecond))
            : TimeSpan.Zero;
        TimeSpan duration = avFrame->duration > 0
            ? TimeSpan.FromTicks((long)(avFrame->duration * _tbSeconds * TimeSpan.TicksPerSecond))
            : TimeSpan.Zero;
        bool keyFrame = (avFrame->flags & FF.AV_FRAME_FLAG_KEY) != 0;

        var frame = _framePool?.Rent() ?? new VideoFrame();
        frame.Reset(width, height, PixelFormat.NV12, resource, timestamp, duration, keyFrame);
        System.Threading.Interlocked.Increment(ref _gpuZeroCopyFrames);
        return frame;
    }
}
