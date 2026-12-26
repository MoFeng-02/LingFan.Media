using LingFan.Media.Abstractions;
using LingFan.Media.Apple.Shared;

namespace LingFan.Media.Renderers.Metal;

// MetalShaderPipeline 的呈现通路分部（部分类，按职责拆分，编译期等价）。
// 软帧（上传 + 着色）与 GPU 零拷贝纹理（IOSurface 导入）两条 Present 路径。
internal sealed unsafe partial class MetalShaderPipeline
{
    /// <summary>用 Shader 路径将软件帧渲染到指定可绘制纹理（不提交——由调用方 presentDrawable + commit）。</summary>
    /// <param name="sw">软件帧。</param>
    /// <param name="dstW">渲染目标像素宽（可绘制纹理宽）。</param>
    /// <param name="dstH">渲染目标像素高（可绘制纹理高）。</param>
    /// <param name="mode">宽高比缩放模式。</param>
    /// <param name="drawable">当前 CAMetalDrawable*（present 目标）。</param>
    /// <param name="targetTexture">可绘制层纹理（渲染目标）。</param>
    internal void Present(ISoftwareFrameResource sw, int dstW, int dstH, AspectRatioMode mode,
        nint drawable, nint targetTexture)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(sw);

        EnsureInitialized();
        nint cb = EncodeSoftwareFrame(sw, dstW, dstH, mode, targetTexture);
        AppleRuntime.objc_msgSend(cb, AppleRuntime.Sel("presentDrawable:"), drawable);
        AppleRuntime.objc_msgSend(cb, AppleRuntime.Sel("commit"));
        // commandBuffer 返回 autoreleased 对象，由调用方（渲染器 Present）的 autorelease 池回收。
    }

    /// <summary>
    /// 用 Shader 路径将软件帧渲染到调用方提供的离屏纹理，并等待 Metal 命令完成。
    /// </summary>
    /// <param name="sw">软件帧。</param>
    /// <param name="dstW">离屏纹理宽（像素）。</param>
    /// <param name="dstH">离屏纹理高（像素）。</param>
    /// <param name="mode">宽高比缩放模式。</param>
    /// <param name="targetTexture">离屏 MTLTexture*（作为渲染目标，不提交到屏幕）。</param>
    /// <param name="signalEvent">可选：在命令缓冲提交前对其编码 signal 的 MTLSharedEvent 句柄（0 表示不发信）。</param>
    /// <param name="signalValue">随 <paramref name="signalEvent"/> 发出的时间线值。</param>
    internal void RenderSoftwareToTexture(ISoftwareFrameResource sw, int dstW, int dstH, AspectRatioMode mode,
        nint targetTexture, nint signalEvent = 0, ulong signalValue = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(sw);

        EnsureInitialized();
        nint cb = EncodeSoftwareFrame(sw, dstW, dstH, mode, targetTexture);
        if (signalEvent != nint.Zero)
            AppleRuntime.objc_msgSend(cb, AppleRuntime.Sel("encodeSignalEvent:value:"), signalEvent, (nuint)signalValue);
        AppleRuntime.objc_msgSend(cb, AppleRuntime.Sel("commit"));
        AppleRuntime.objc_msgSend(cb, AppleRuntime.Sel("waitUntilCompleted"));
    }

    /// <summary>把软件帧上传并编码到指定纹理的渲染命令缓冲（尚未提交）。</summary>
    private nint EncodeSoftwareFrame(ISoftwareFrameResource sw, int dstW, int dstH, AspectRatioMode mode,
        nint targetTexture)
    {

        // 渲染 Pass（自动释放对象，处于渲染器包装的 autorelease 池内）
        nint rpDesc = AppleRuntime.objc_msgSend(AppleRuntime.Class("MTLRenderPassDescriptor"), AppleRuntime.Sel("renderPassDescriptor"));
        nint caArr = AppleRuntime.objc_msgSend(rpDesc, AppleRuntime.Sel("colorAttachments"));
        nint ca0 = AppleRuntime.objc_msgSend(caArr, AppleRuntime.Sel("objectAtIndexedSubscript:"), (nuint)0);
        AppleRuntime.objc_msgSend(ca0, AppleRuntime.Sel("setTexture:"), targetTexture);
        AppleRuntime.objc_msgSend(ca0, AppleRuntime.Sel("setLoadAction:"), MetalConstants.LoadActionClear);
        AppleRuntime.MTLClearColor cc = new() { Red = 0, Green = 0, Blue = 0, Alpha = 1 };
        AppleRuntime.objc_msgSend(ca0, AppleRuntime.Sel("setClearColor:"), cc);
        AppleRuntime.objc_msgSend(ca0, AppleRuntime.Sel("setStoreAction:"), MetalConstants.StoreActionStore);

        nint cb = AppleRuntime.objc_msgSend(_queue, AppleRuntime.Sel("commandBuffer"));
        nint enc = AppleRuntime.objc_msgSend(cb, AppleRuntime.Sel("renderCommandEncoderWithDescriptor:"), rpDesc);

        // 顶点缓冲（持久）+ 缩放/居中（信箱/裁剪）
        AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("setVertexBuffer:offset:atIndex:"), _vbo, (nuint)0, (nuint)0);
        ComputeScale(sw.Width, sw.Height, dstW, dstH, mode, out float sx, out float sy);
        float[] su = { sx, sy, 0f, 0f };
        fixed (float* sup = su)
            AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("setVertexBytes:length:atIndex:"), (nint)sup, (nuint)16, (nuint)1);

        var span = sw.ReadOnlyData.Span;
        fixed (byte* basePtr = span)
        {
            int w = sw.Width, h = sw.Height;
            switch (sw.Format)
            {
                case PixelFormat.BGRA32:
                case PixelFormat.RGBA32:
                {
                    int bpp = 4;
                    int stride = sw.Stride > 0 ? sw.Stride : w * bpp;
                    nuint pf = sw.Format == PixelFormat.BGRA32 ? MetalConstants.BGRA8Unorm : MetalConstants.RGBA8Unorm;
                    nint tex = GetPlaneTexture(0, w, h, pf);
                    UploadPlane(tex, w, h, bpp, stride, sw.Format, basePtr);
                    AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("setRenderPipelineState:"), _rgbPipeline);
                    AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("setFragmentTexture:atIndex:"), tex, (nuint)0);
                    AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("drawPrimitives:vertexStart:vertexCount:"), MetalConstants.PrimitiveTypeTriangleStrip, (nuint)0, (nuint)4);
                    break;
                }

                case PixelFormat.RGB24:
                {
                    int stride = sw.Stride > 0 ? sw.Stride : w * 3;
                    nint tex = GetPlaneTexture(0, w, h, MetalConstants.RGBA8Unorm);
                    UploadPlane(tex, w, h, 3, stride, PixelFormat.RGB24, basePtr);
                    AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("setRenderPipelineState:"), _rgbPipeline);
                    AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("setFragmentTexture:atIndex:"), tex, (nuint)0);
                    AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("drawPrimitives:vertexStart:vertexCount:"), MetalConstants.PrimitiveTypeTriangleStrip, (nuint)0, (nuint)4);
                    break;
                }

                case PixelFormat.YUV420P:
                case PixelFormat.YUV422P:
                case PixelFormat.YUV444P:
                {
                    (int cw, int ch) = sw.Format switch
                    {
                        PixelFormat.YUV444P => (w, h),
                        PixelFormat.YUV422P => ((w + 1) / 2, h),
                        _ => ((w + 1) / 2, (h + 1) / 2),
                    };
                    int ySize = w * h;
                    int cSize = cw * ch;
                    nint ty = GetPlaneTexture(0, w, h, MetalConstants.R8Unorm);
                    nint tu = GetPlaneTexture(1, cw, ch, MetalConstants.R8Unorm);
                    nint tv = GetPlaneTexture(2, cw, ch, MetalConstants.R8Unorm);
                    UploadPlane(ty, w, h, 1, w, sw.Format, basePtr);
                    UploadPlane(tu, cw, ch, 1, cw, sw.Format, basePtr + ySize);
                    UploadPlane(tv, cw, ch, 1, cw, sw.Format, basePtr + ySize + cSize);
                    AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("setRenderPipelineState:"), _yuvPipeline);
                    AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("setFragmentTexture:atIndex:"), ty, (nuint)0);
                    AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("setFragmentTexture:atIndex:"), tu, (nuint)1);
                    AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("setFragmentTexture:atIndex:"), tv, (nuint)2);
                    AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("drawPrimitives:vertexStart:vertexCount:"), MetalConstants.PrimitiveTypeTriangleStrip, (nuint)0, (nuint)4);
                    break;
                }

                case PixelFormat.NV12:
                case PixelFormat.NV21:
                {
                    int uvW = (w + 1) / 2;
                    int uvH = (h + 1) / 2;
                    int ySize = w * h;
                    nint ty = GetPlaneTexture(0, w, h, MetalConstants.R8Unorm);
                    nint tuv = GetPlaneTexture(1, uvW, uvH, MetalConstants.RG8Unorm);
                    UploadPlane(ty, w, h, 1, w, sw.Format, basePtr);
                    UploadPlane(tuv, uvW, uvH, 2, uvW * 2, sw.Format, basePtr + ySize);
                    AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("setRenderPipelineState:"), _nvPipeline);
                    AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("setFragmentTexture:atIndex:"), ty, (nuint)0);
                    AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("setFragmentTexture:atIndex:"), tuv, (nuint)1);
                    int swap = sw.Format == PixelFormat.NV21 ? 1 : 0;
                    int* fp = &swap;
                    AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("setFragmentBytes:length:atIndex:"), (nint)fp, (nuint)4, (nuint)0);
                    AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("drawPrimitives:vertexStart:vertexCount:"), MetalConstants.PrimitiveTypeTriangleStrip, (nuint)0, (nuint)4);
                    break;
                }

                default:
                    throw new NotSupportedException(
                        $"Metal 渲染器不支持像素格式 {sw.Format}。支持 BGRA32/RGBA32/RGB24/YUV420P/YUV422P/YUV444P/NV12/NV21。");
            }
        }

        AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("endEncoding"));
        return cb;
    }

    /// <summary>
    /// 零拷贝 GPU 纹理呈现：IOSurface 导入纹理直接绑定采样（无上传拷贝），
    /// 渲染 Pass / 缩放 / 提交与软帧路径同源。
    /// </summary>
    /// <param name="gpu">GPU 纹理帧资源（IOSurface 导入）。</param>
    /// <param name="dstW">渲染目标像素宽。</param>
    /// <param name="dstH">渲染目标像素高。</param>
    /// <param name="mode">宽高比缩放模式。</param>
    /// <param name="drawable">当前 CAMetalDrawable*（present 目标）。</param>
    /// <param name="targetTexture">可绘制层纹理（渲染目标）。</param>
    /// <exception cref="NotSupportedException">纹理类型或格式不在零拷贝支持面。</exception>
    internal void PresentGpu(IGpuTextureResource gpu, int dstW, int dstH, AspectRatioMode mode,
        nint drawable, nint targetTexture)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(gpu);
        if (gpu is not MetalIOSurfaceTextureResource imported)
            throw new NotSupportedException(
                $"Metal 零拷贝呈现仅支持 IOSurface 导入纹理（{nameof(MetalIOSurfaceTextureResource)}），收到 {gpu.GetType().Name}。");

        EnsureInitialized();

        nint cb = EncodeGpuFrame(imported, dstW, dstH, mode, targetTexture);
        AppleRuntime.objc_msgSend(cb, AppleRuntime.Sel("presentDrawable:"), drawable);
        AppleRuntime.objc_msgSend(cb, AppleRuntime.Sel("commit"));
        // Present 返回即释放借用帧，须等 GPU 完成源纹理采样，避免解码池过早复写切片。
        AppleRuntime.objc_msgSend(cb, AppleRuntime.Sel("waitUntilCompleted"));
        // commandBuffer 返回 autoreleased 对象，由调用方（渲染器 Present）的 autorelease 池回收。
    }

    /// <summary>
    /// 把 GPU 帧渲染到调用方提供的离屏纹理，并等待 Metal 命令完成。
    /// </summary>
    /// <param name="gpu">GPU 纹理帧资源（IOSurface 导入）。</param>
    /// <param name="dstW">离屏纹理宽（像素）。</param>
    /// <param name="dstH">离屏纹理高（像素）。</param>
    /// <param name="mode">宽高比缩放模式。</param>
    /// <param name="targetTexture">离屏 MTLTexture*（作为渲染目标，不提交到屏幕）。</param>
    /// <param name="signalEvent">可选：在命令缓冲提交前对其编码 signal 的 MTLSharedEvent 句柄（0 表示不发信）。</param>
    /// <param name="signalValue">随 <paramref name="signalEvent"/> 发出的时间线值。</param>
    /// <exception cref="NotSupportedException">纹理类型或格式不在零拷贝支持面。</exception>
    internal void RenderGpuToTexture(IGpuTextureResource gpu, int dstW, int dstH, AspectRatioMode mode,
        nint targetTexture, nint signalEvent = 0, ulong signalValue = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(gpu);
        if (gpu is not MetalIOSurfaceTextureResource imported)
            throw new NotSupportedException(
                $"Metal 离屏呈现仅支持 IOSurface 导入纹理（{nameof(MetalIOSurfaceTextureResource)}），收到 {gpu.GetType().Name}。");

        EnsureInitialized();
        nint cb = EncodeGpuFrame(imported, dstW, dstH, mode, targetTexture);
        if (signalEvent != nint.Zero)
            AppleRuntime.objc_msgSend(cb, AppleRuntime.Sel("encodeSignalEvent:value:"), signalEvent, (nuint)signalValue);
        AppleRuntime.objc_msgSend(cb, AppleRuntime.Sel("commit"));
        AppleRuntime.objc_msgSend(cb, AppleRuntime.Sel("waitUntilCompleted"));
        // 等待本次命令完成后再返回，调用方可将该 IOSurface 交给独立消费者采样，无需跨队列信号量。
    }

    /// <summary>把 GPU 帧编码到指定纹理的渲染命令缓冲（尚未提交）。</summary>
    private nint EncodeGpuFrame(MetalIOSurfaceTextureResource imported, int dstW, int dstH,
        AspectRatioMode mode, nint targetTexture)
    {
        nint rpDesc = AppleRuntime.objc_msgSend(AppleRuntime.Class("MTLRenderPassDescriptor"), AppleRuntime.Sel("renderPassDescriptor"));
        nint caArr = AppleRuntime.objc_msgSend(rpDesc, AppleRuntime.Sel("colorAttachments"));
        nint ca0 = AppleRuntime.objc_msgSend(caArr, AppleRuntime.Sel("objectAtIndexedSubscript:"), (nuint)0);
        AppleRuntime.objc_msgSend(ca0, AppleRuntime.Sel("setTexture:"), targetTexture);
        AppleRuntime.objc_msgSend(ca0, AppleRuntime.Sel("setLoadAction:"), MetalConstants.LoadActionClear);
        AppleRuntime.MTLClearColor cc = new() { Red = 0, Green = 0, Blue = 0, Alpha = 1 };
        AppleRuntime.objc_msgSend(ca0, AppleRuntime.Sel("setClearColor:"), cc);
        AppleRuntime.objc_msgSend(ca0, AppleRuntime.Sel("setStoreAction:"), MetalConstants.StoreActionStore);

        nint cb = AppleRuntime.objc_msgSend(_queue, AppleRuntime.Sel("commandBuffer"));
        nint enc = AppleRuntime.objc_msgSend(cb, AppleRuntime.Sel("renderCommandEncoderWithDescriptor:"), rpDesc);

        AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("setVertexBuffer:offset:atIndex:"), _vbo, (nuint)0, (nuint)0);
        ComputeScale(imported.Width, imported.Height, dstW, dstH, mode, out float sx, out float sy);
        float[] su = { sx, sy, 0f, 0f };
        unsafe
        {
            fixed (float* sup = su)
                AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("setVertexBytes:length:atIndex:"), (nint)sup, (nuint)16, (nuint)1);

            switch (imported.Format)
            {
                case PixelFormat.BGRA32:
                    AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("setRenderPipelineState:"), _rgbPipeline);
                    AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("setFragmentTexture:atIndex:"), imported.NativeTextureHandle, (nuint)0);
                    break;

                case PixelFormat.NV12:
                    AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("setRenderPipelineState:"), _nvPipeline);
                    AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("setFragmentTexture:atIndex:"), imported.NativeTextureHandle, (nuint)0);
                    AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("setFragmentTexture:atIndex:"), imported.ChromaTextureHandle, (nuint)1);
                    int swap = 0; // NV12：CbCr 序与着色器默认一致
                    int* fp = &swap;
                    AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("setFragmentBytes:length:atIndex:"), (nint)fp, (nuint)4, (nuint)0);
                    break;

                default:
                    AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("endEncoding"));
                    throw new NotSupportedException($"Metal 零拷贝呈现不支持格式 {imported.Format}（支持 NV12 / BGRA32）。");
            }

            AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("drawPrimitives:vertexStart:vertexCount:"), MetalConstants.PrimitiveTypeTriangleStrip, (nuint)0, (nuint)4);
        }

        AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("endEncoding"));
        return cb;
    }
}
