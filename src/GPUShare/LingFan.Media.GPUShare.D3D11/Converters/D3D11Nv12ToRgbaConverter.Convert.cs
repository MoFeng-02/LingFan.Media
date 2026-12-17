using System;
using System.Runtime.InteropServices;

namespace LingFan.Media.GPUShare.D3D11;

// D3D11Nv12ToRgbaConverter 的转换主流程职责段（部分类，按职责拆分，编译期等价）。
// VideoProcessor 分部管处理器/枚举器生命周期；Staging 分部管中转纹理；Diagnostics 分部管失败诊断；
// 构造与 Dispose 在主文件。
public sealed partial class D3D11Nv12ToRgbaConverter
{
    /// <summary>
    /// 把 NV12 纹理（指定切片）转换为 RGBA32 纹理，返回其 DXGI 共享句柄与原始纹理指针。
    /// </summary>
    /// <param name="nv12TexturePtr">NV12 D3D11 纹理指针（avFrame->data[0]）。</param>
    /// <param name="subresourceIndex">NV12 纹理数组切片索引（avFrame->data[1]）。</param>
    /// <param name="width">帧宽。</param>
    /// <param name="height">帧高。</param>
    /// <param name="rgbaSharedHandle">成功时为 RGBA 纹理的 DXGI 共享句柄；失败为 Zero。</param>
    /// <param name="rgbaTexture">成功时为 RGBA 纹理指针（调用方在生产者导入后负责 Release）；失败为 Zero。</param>
    /// <param name="failure">失败时承载具体异常（含失败步骤与 HRESULT）；成功为 <c>null</c>。</param>
    /// <returns>转换是否成功。</returns>
    public unsafe bool TryConvert(
        IntPtr nv12TexturePtr, int subresourceIndex, int width, int height,
        out IntPtr rgbaSharedHandle, out IntPtr rgbaTexture, out Exception? failure)
    {
        failure = null;
        rgbaSharedHandle = IntPtr.Zero;
        rgbaTexture = IntPtr.Zero;

        if (nv12TexturePtr == IntPtr.Zero || width <= 0 || height <= 0)
        {
            failure = new ArgumentException($"无效输入：texture=0x{nv12TexturePtr:X} W={width} H={height}");
            return false;
        }

        // output 由本方法创建；成功经 out 转移给调用方（不 Release），失败路径才 Release。
        IntPtr output = IntPtr.Zero;
        // 输入 NV12 纹理 DESC（内容描述 Input 尺寸 + 诊断用；GetTexture2DDesc 为只读方法，不影响 ffmpeg 所有权）。
        // 须在 EnsureProcessor 之前读：内容描述的 InputWidth/InputHeight 用纹理实际尺寸（含宏块对齐填充），
        // 用帧尺寸会让驱动在 Blt 校验维度不匹配 -> E_INVALIDARG。
        D3D11Texture2DDesc inputTexDesc = default;
        try
        {
            inputTexDesc = D3D11Interop.GetTexture2DDesc(nv12TexturePtr);

            // 源表面格式门控：本转换器按双平面语义处理 NV12（8-bit）与 P010（10-bit），
            // 中转纹理与源格式一致；其它格式一律拒绝，由调用方回落。
            if (inputTexDesc.Format != D3D11Interop.FormatNv12 && inputTexDesc.Format != D3D11Interop.FormatP010)
            {
                failure = new NotSupportedException(
                    $"不支持的硬解表面格式（DXGI 格式值={inputTexDesc.Format}），仅支持 NV12 / P010。");
                return false;
            }

            EnsureProcessor((int)inputTexDesc.Width, (int)inputTexDesc.Height, width, height);

            // 1. 创建 RGBA 输出纹理（RenderTarget + 共享，供渲染器跨 API 导入）。
            var rgbaDesc = new D3D11Texture2DDesc
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = 1,
                ArraySize = 1,
                Format = D3D11Interop.FormatB8G8R8A8Unorm,
                SampleDesc = new DxgiSampleDesc { Count = 1, Quality = 0 },
                Usage = 0, // D3D11_USAGE_DEFAULT
                // RenderTarget：VideoProcessorBlt 的输出视图硬性要求（D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW）。
                // ShaderResource：跨 API 消费方（Direct2D / Win2D 的 CreateBitmapFromDxgiSurface）要求
                //   被采样的纹理带 D3D11_BIND_SHADER_RESOURCE，否则 CreateBitmap 直接失败。
                //   两者共存是 D3D11 明确允许的组合，不改变 VideoProcessor 的行为，也不影响已有的
                //   「导入为共享句柄」消费路径（那条路径走 OpenSharedResource1 + CopyResource，不查 BindFlags）。
                BindFlags = D3D11Interop.BindRenderTarget | D3D11Interop.BindShaderResource,
                CPUAccessFlags = 0,
                // NT 句柄：渲染器侧经 ID3D11Device1.OpenSharedResource1 打开（仅接受 NT 句柄）。
                MiscFlags = D3D11Interop.RgbaTextureMiscFlags, // SharedKeyedMutex | SharedNTHandle
            };
            output = D3D11Interop.CreateTexture2D(_devicePtr, rgbaDesc);

            // 2. 输入/输出视图 + KeyedMutex + VideoProcessorBlt + Flush。
            // 视图每帧释放（finally 中 Release），避免每帧泄漏 2 个视频处理器视图；
            // blt+Flush 后 GPU 在途命令由 D3D11 运行时保活，可安全释放视图。
            IntPtr inputView = IntPtr.Zero;
            IntPtr outputView = IntPtr.Zero;
            IntPtr keyedMutexPtr = IntPtr.Zero;
            bool acquired = false;
            try
            {
                // VP 输入使用普通双平面中转纹理（绕过 DECODER 绑定 + 数组纹理的驱动限制）：
                // 1) 确保中转纹理（ArraySize=1, BindFlags=0, MiscFlags=0，格式随源表面）存在。
                EnsureSingleIntermediate((int)inputTexDesc.Width, (int)inputTexDesc.Height, inputTexDesc.Format);

                // 2) 把 ffmpeg 硬解切片的两个平面（Y + UV）拷到普通纹理。
                // 双平面 Texture2DArray 的子资源布局：Y 面 sub=S，UV 面 sub=S+ArraySize（MipLevels=1 时）。
                uint srcArraySize = inputTexDesc.ArraySize;
                // Y 面：解码器切片 subresourceIndex -> 普通 sub 0
                D3D11Interop.CopySubresourceRegion(
                    _contextPtr, _singleIntermediatePtr, 0, 0, 0, 0, nv12TexturePtr, (uint)subresourceIndex, IntPtr.Zero);
                // UV 面：解码器切片 subresourceIndex+ArraySize -> 普通 sub 1
                D3D11Interop.CopySubresourceRegion(
                    _contextPtr, _singleIntermediatePtr, 1, 0, 0, 0, nv12TexturePtr,
                    (uint)subresourceIndex + srcArraySize, IntPtr.Zero);

                // 3) 在普通 NV12 纹理上建 VP 输入视图（ArraySlice=0，因为普通纹理 ArraySize=1）。
                var inputDesc = new D3D11VideoProcessorInputViewDesc
                {
                    FourCC = 0,
                    ViewDimension = 1, // D3D11_VPIV_DIMENSION_TEXTURE_2D
                    MipSlice = 0,
                    ArraySlice = 0, // 普通纹理，只有 1 个切片
                };
                inputView = D3D11Interop.CreateVideoProcessorInputView(_videoDevicePtr, _singleIntermediatePtr, _enumeratorPtr, inputDesc);

                var outputDesc = new D3D11VideoProcessorOutputViewDesc
                {
                    ViewDimension = 1, // D3D11_VPOV_DIMENSION_TEXTURE2D
                    MipSlice = 0,
                    // FirstArraySlice/ArraySize 未用（Texture2D 维度），恒 0。
                };
                outputView = D3D11Interop.CreateVideoProcessorOutputView(_videoDevicePtr, output, _enumeratorPtr, outputDesc);

                // 输出纹理以 SharedKeyedMutex 创建，跨设备共享须先 Acquire 再写入。
                if (D3D11Interop.TryQueryInterface(output, D3D11Interop.IID_IDXGIKeyedMutex, out keyedMutexPtr))
                {
                    D3D11Interop.AcquireSync(keyedMutexPtr, 0, KeyedMutexTimeoutMs);
                    acquired = true;
                }

                // 3. VideoProcessorBlt：NV12 -> BGRA。先试直写共享输出纹理；
                //    部分驱动拒绝直写 SharedKeyedMutex|SharedNTHandle 纹理（E_INVALIDARG），
                //    失败则切换 staging 中转（Blt->非共享纹理->CopySubresourceRegion->共享纹理，全程 GPU 内）。
                var stream = new D3D11VideoProcessorStream
                {
                    Enable = 1,
                    OutputIndex = 0,
                    InputFrameOrField = 0,
                    PastFrames = 0,
                    FutureFrames = 0,
                    ppPastFrames = IntPtr.Zero,
                    pInputSurface = inputView,
                    ppFutureFrames = IntPtr.Zero,
                };
                bool bltDone = false;
                if (!_directBltFailed)
                {
                    try
                    {
                        D3D11Interop.VideoProcessorBlt(_videoContextPtr, _processorPtr, outputView, 0, stream);
                        bltDone = true;
                    }
                    catch (COMException)
                    {
                        // 直写共享纹理失败（非致命）：置标志，本帧及后续帧走 staging 中转。
                        _directBltFailed = true;
                    }
                }
                if (!bltDone)
                {
                    EnsureStaging(width, height);
                    IntPtr stagingView = IntPtr.Zero;
                    try
                    {
                        stagingView = D3D11Interop.CreateVideoProcessorOutputView(
                            _videoDevicePtr, _stagingPtr, _enumeratorPtr, outputDesc);
                        D3D11Interop.VideoProcessorBlt(_videoContextPtr, _processorPtr, stagingView, 0, stream);
                        // staging 写入成功 -> GPU 内拷入共享输出纹理（CopySubresourceRegion，绝对槽位 46）。
                        D3D11Interop.CopySubresourceRegion(
                            _contextPtr, output, 0, 0, 0, 0, _stagingPtr, 0, IntPtr.Zero);
                        if (!_stagingAnnounced)
                        {
                            _stagingAnnounced = true;
                            Console.Error.WriteLine(
                                "[NV12-BLT] 直写共享纹理 Blt 失败(E_INVALIDARG)，已切换 staging 中转路径" +
                                "（Blt→非共享BGRA→CopySubresourceRegion→共享BGRA，全程 GPU 内零 CPU 回读）");
                        }
                    }
                    finally
                    {
                        if (stagingView != IntPtr.Zero)
                            D3D11Interop.Release(stagingView);
                    }
                }

                // 4. 确保 GPU 命令提交（绝对槽位 111）。
                D3D11Interop.Flush(_contextPtr);
            }
            finally
            {
                // 写入完成即释放锁，使跨 API 消费者（GL/Vulkan）可安全采样。
                if (acquired && keyedMutexPtr != IntPtr.Zero)
                    D3D11Interop.ReleaseSync(keyedMutexPtr, 0);
                if (keyedMutexPtr != IntPtr.Zero)
                {
                    D3D11Interop.Release(keyedMutexPtr);
                    keyedMutexPtr = IntPtr.Zero;
                }

                // 视图每帧释放（无论成功/异常）。
                if (inputView != IntPtr.Zero)
                {
                    D3D11Interop.Release(inputView);
                    inputView = IntPtr.Zero;
                }

                if (outputView != IntPtr.Zero)
                {
                    D3D11Interop.Release(outputView);
                    outputView = IntPtr.Zero;
                }
            }

            // 5. 取 DXGI 共享句柄（output 纹理仍由本方法持有并 out 返回）。
            rgbaSharedHandle = D3D11SharedHandle.GetSharedHandle(output);
            if (rgbaSharedHandle == IntPtr.Zero)
            {
                failure = new InvalidOperationException("IDXGIResource1::CreateSharedHandle 返回空句柄");
                D3D11Interop.Release(output);
                return false;
            }

            rgbaTexture = output;
            return true;
        }
        catch (Exception ex)
        {
            // 任意失败（VideoProcessorBlt / 视图创建 / 共享句柄等）-> 释放本方法创建的 output，回落 CPU 传输。
            failure = DiagnoseFailure(ex, output, nv12TexturePtr, subresourceIndex, width, height, inputTexDesc);
            if (output != IntPtr.Zero)
                D3D11Interop.Release(output);
            return false;
        }
    }
}