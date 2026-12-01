using LingFan.Media.Renderers.D3D11.DirectComposition;
using LingFan.Media.Renderers.D3D11.Shaders;

namespace LingFan.Media.Renderers.D3D11;

// D3D11Renderer 的呈现与设备丢失职责段（部分类，按职责拆分，编译期等价）。
// 主文件持有字段/构造/属性与 Dispose 族；帧路径在 FramePaths 分部。
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed partial class D3D11Renderer
{
// Present 分派软帧/GPU 纹理帧路径（实际路径在 FramePaths 分部）；ThrowIfDeviceLost 附带 DeviceRemovedReason 诊断。
    /// <inheritdoc/>
    public void Present(VideoFrame frame)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(frame);

        lock (_gate)
        {
            if (_disposed) return; // 竞态兜底：Dispose 已在锁外置位，丢弃本帧避免触碰已释放 SwapChain
            if (!_attached || _backBuffer is null || _swapChain is null)
            {
                throw new InvalidOperationException("渲染器未附加渲染目标，无法 Present。");
            }

            var backBufferDesc = _backBuffer.Description;
            bool sizeMatches = (uint)frame.Width == backBufferDesc.Width &&
                               (uint)frame.Height == backBufferDesc.Height;

            //  首帧一次性：把「源->目标」缩放比摊开。判定混叠的前置量——
            //    平面纹理已开 MipLevels=0 + GenerateMips，Present 时 RegenerateMips() 重建 mip 链，
            //    着色器用 Sample（自动 LOD）走硬件三线性缩小；非整数多倍缩小时三线性显著优于纯双线性，
            //    但仍非完美（mip 预滤波会丢部分高频细节）。本日志仅供观察缩放比，摩尔纹已被 mipmap 大幅抑制。
            if (!_loggedScaleOnce)
            {
                _loggedScaleOnce = true;
                double sx = backBufferDesc.Width == 0 ? 0 : frame.Width / (double)backBufferDesc.Width;
                double sy = backBufferDesc.Height == 0 ? 0 : frame.Height / (double)backBufferDesc.Height;
                double worst = Math.Max(sx, sy);
                string verdict = worst <= 1.0 ? "放大或1:1（无缩小混叠风险）"
                               : worst <= 2.0 ? "轻度缩小（双线性尚可，混叠有限）"
                               : "多倍缩小（mipmap 三线性 LOD 已激活，摩尔纹被大幅抑制；高频细节仍略损）";
                _logger.LogInformation(
                    "[D3D11-SCALE] 源帧={SrcW}x{SrcH} backbuffer={DstW}x{DstH} | 缩小倍率 x={Sx:F2} y={Sy:F2} | " +
                    "整数倍={IsInt} | 判定={Verdict}",
                    frame.Width, frame.Height, backBufferDesc.Width, backBufferDesc.Height,
                    sx, sy, Math.Abs(sx - Math.Round(sx)) < 1e-6 && Math.Abs(sy - Math.Round(sy)) < 1e-6,
                    verdict);
            }

            // Pattern matching 匹配 IFrameResource 类型（AOT 安全）
            // Resource 可为 null（池化空壳），null 走 default 分支
            switch (frame.Resource)
            {
                case SoftwareFrameResource sw:
                    // Shader 分支决策：YUV 格式或尺寸不匹配 -> Shader 路径（GPU 缩放 + YUV->RGB）；
                    // BGRA32/RGBA32 且尺寸一致 -> CopyResource 快路径（零 Shader 开销）
                    if (D3D11ShaderPipeline.IsYuvFormat(sw.Format) || !sizeMatches || sw.Format == PixelFormat.RGBA32)
                    {
                        _shaderPipeline ??= new D3D11ShaderPipeline(_device, _context);
                        _shaderPipeline.Present(sw, _renderTargetView!,
                            (int)backBufferDesc.Width, (int)backBufferDesc.Height, _scaleMode);
                    }
                    else
                    {
                        PresentSoftwareFrame(sw, frame.Width, frame.Height);
                    }
                    break;

                case IGpuTextureResource gpu:
                    // GPU 纹理帧（DXVA 硬解输出）
                    // NV12/NV21：无 SRV 绑定，经中间 SRV 纹理 + Shader 缩放/转换
                    // BGRA32/RGBA32：尺寸一致时 CopySubresourceRegion 快路径（支持纹理数组）；
                    //   尺寸不符窗口（源分辨率 不等于 渲染目标，属正常缩放场景）时经 Shader 采样缩放（零 CPU 往返）
                    if (D3D11ShaderPipeline.IsYuvFormat(gpu.Format))
                    {
                        _shaderPipeline ??= new D3D11ShaderPipeline(_device, _context);
                        PresentGpuTextureViaShader(gpu, (int)backBufferDesc.Width, (int)backBufferDesc.Height, _scaleMode);
                    }
                    else if (sizeMatches)
                    {
                        PresentGpuTexture(gpu);
                    }
                    else
                    {
                        _shaderPipeline ??= new D3D11ShaderPipeline(_device, _context);
                        PresentGpuTextureViaShaderBgra(gpu, (int)backBufferDesc.Width, (int)backBufferDesc.Height, _scaleMode);
                    }
                    break;

                default:
                    throw new NotSupportedException(
                        $"不支持的帧资源类型：{frame.Resource?.GetType().Name ?? "null"}。" +
                        "D3D11 渲染器支持 SoftwareFrameResource 和 IGpuTextureResource。");
            }

            //  诊断门控 LINGFAN_D3D11_DUMP=N：在 Present【之前】把已着色完成的 backbuffer 回读落盘。
            //    这是切开问题空间的决定性判据——
            //      backbuffer 干净 则 上传 + Shader 无辜，责任在呈现/合成侧（SwapChain/DComp/DWM/节奏）；
            //      backbuffer 脏   则 责任在上传/Shader 路径，与合成无关。
            //    默认 DumpCount=0，此分支完全不执行。
            //    采样偏差防护：DUMP_SKIP 跳过开头 N 次 Present，DUMP_EVERY 拉开样本间隔，
            //    避免全部样本挤在视频头 1 秒内而漏掉中后段才显现的问题。
            _presentSeq++;
            if (_dumpRemaining > 0 &&
                _presentSeq > D3D11Diagnostics.DumpSkip &&
                (_presentSeq - D3D11Diagnostics.DumpSkip - 1) % D3D11Diagnostics.DumpEvery == 0)
            {
                _dumpRemaining--;
                try
                {
                    string stat = D3D11Diagnostics.DumpBackBuffer(_device, _context, _backBuffer, ++_dumpIndex);
                    _logger.LogInformation("[D3D11-DUMP] present#{Seq} {Stat}", _presentSeq, stat);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("[D3D11-DUMP] backbuffer 回读失败：{Message}", ex.Message);
                }
            }

            // 交换 SwapChain（SyncInterval 默认 1；LINGFAN_D3D11_SYNC=0 可二分「阻塞式 Present 造成的卡顿/延迟」）
            // 检查 Present 返回值——DEVICE_REMOVED/RESET（TDR/驱动崩溃/GPU 拔出）
            // 时设备及全部资源永久失效，抛中立 GpuDeviceLostException 供会话层重建。
            var presentResult = _swapChain.Present(D3D11Diagnostics.SyncInterval, PresentFlags.None);
            ThrowIfDeviceLost(presentResult, "Present");
        }
    }

    /// <summary>
    /// 识别设备丢失类 HRESULT 并抛 <see cref="GpuDeviceLostException"/>。
    /// 附带 <c>GetDeviceRemovedReason</c> 诊断（DXGI_ERROR_DEVICE_HUNG/DRIVER_INTERNAL_ERROR 等）。
    /// </summary>
    private void ThrowIfDeviceLost(SharpGen.Runtime.Result result, string operation)
    {
        if (result.Success) return;

        if (result == Vortice.DXGI.ResultCode.DeviceRemoved || result == Vortice.DXGI.ResultCode.DeviceReset)
        {
            var reason = _device.DeviceRemovedReason;
            _logger.LogError("D3D11 设备丢失（{Operation}）：HRESULT=0x{Code:X8}，DeviceRemovedReason=0x{Reason:X8}",
                operation, result.Code, reason.Code);
            throw new GpuDeviceLostException(
                $"D3D11 设备已丢失（{operation} 返回 0x{result.Code:X8}，" +
                $"DeviceRemovedReason=0x{reason.Code:X8}）。需释放并重建渲染会话。");
        }

        throw new InvalidOperationException($"D3D11 {operation} 失败：HRESULT=0x{result.Code:X8}。");
    }

}
