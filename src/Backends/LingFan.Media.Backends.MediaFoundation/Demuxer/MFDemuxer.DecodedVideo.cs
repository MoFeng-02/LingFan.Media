using System.Runtime.Versioning;
using LingFan.Media.Backends.MediaFoundation.Interop;

namespace LingFan.Media.Backends.MediaFoundation.Demuxer;

// MFDemuxer 的已解码视频直通职责段（部分类，由 Extract 段再拆，编译期等价）。
// 字段与核心编排（ctor/Open/ReadPacket/Seek/Dispose）在主文件；IMFSourceReader 同步 COM 调用，COM 线程亲和。
internal sealed partial class MFDemuxer
{
    /// <summary>
    /// 把「SourceReader 已解码」的视频样本打包为直通 <see cref="MediaPacket"/>（优先 GPU 纹理零拷贝）。
    /// </summary>
    /// <param name="samplePtr">IMFSample*（<b>引用归调用方</b>，本方法不释放）。</param>
    /// <param name="streamIndex">MF 流索引。</param>
    /// <param name="sampleTimeTicks">ReadSample 回填的样本时间（100ns）。</param>
    /// <returns>直通包；提取失败返回 <see langword="null"/>（按流 tick 处理，交由上层重试）。</returns>
    /// <remarks>
    /// <para><b>路径(1)（目标）</b>：<c>GetBufferByIndex(0)</c> -> QI <c>IMFDXGIBuffer</c> -> <c>ID3D11Texture2D</c>
    /// 则 帧全程留在显存，<see cref="MediaPacket.DecodedFrameResource"/> 承载纹理所有权，
    /// 一路交到 <c>D3D11Renderer.PresentGpuTexture</c> 做 <c>CopySubresourceRegion</c> 上屏。真·零拷贝。</para>
    /// <para><b>绝不能</b>用 <c>ConvertToContiguousBuffer</c> 取 DXVA buffer：其契约就是「合并并读回连续系统内存」，
    /// 永远返回 CPU buffer，用它做零拷贝在原理上注定失败。</para>
    /// <para><b>路径(2)（回落）</b>：样本不是 DXGI buffer（= 解码输出落在系统内存）时，
    /// 走 <c>ConvertToContiguousBuffer</c> 取 NV12 字节，配 <c>Width/Height/Stride</c> 交给下游直通成 <c>VideoFrame</c>。
    /// 收益：省掉 MFVideoDecoder 的第二次 MFT 解码。</para>
    /// <para><b>诊断</b>：首帧一次性打印命中的是哪条路径 + 失败 HRESULT，避免逐帧刷屏又不至于静默失效。</para>
    /// </remarks>
    private MediaPacket? ExtractDecodedVideoPacket(IntPtr samplePtr, int streamIndex, long sampleTimeTicks)
    {
        // 时间戳：ReadSample 已回填（100ns）。时长优先读 sample 自带（IMFSample.GetSampleDuration = 绝对槽 34 -> 同 MFVideoDecoder）。
        TimeSpan ts = sampleTimeTicks > 0 ? TimeSpan.FromTicks(sampleTimeTicks) : TimeSpan.Zero;
        TimeSpan dur = TimeSpan.Zero;
        if (MfVTable.Get<IMFSample_GetSampleDuration>(samplePtr, 34)(samplePtr, out long rawDur) >= 0 && rawDur > 0)
            dur = TimeSpan.FromTicks(rawDur);

        // 关键帧标记（IMFSample 继承 IMFAttributes，GetUINT32 = slotIndex 4）
        Guid cleanPointKey = MFConstants.MFSampleExtension_CleanPoint;
        bool keyFrame = MfVTable.Get<IMFMediaType_GetUINT32>(samplePtr, 4)(samplePtr, ref cleanPointKey, out uint cleanPoint) >= 0
                        && cleanPoint != 0;

        int width = _decodedVideoWidth;
        int height = _decodedVideoHeight;
        if (width <= 0 || height <= 0)
        {
            if (!_loggedVideoPathOnce)
            {
                _loggedVideoPathOnce = true;
                _logger.LogWarning("[MF-D3D] 视频流 {Index} 解码输出尺寸未知（{W}x{H}），无法打包直通帧", streamIndex, width, height);
            }
            return null;
        }

        // 路径(1)：DXGI 纹理零拷贝（GetBufferByIndex = 绝对槽 40 -> slotIndex 37）
        int hr = MfVTable.Get<IMFSample_GetBufferByIndex>(samplePtr, 37)(samplePtr, 0, out IntPtr rawBuffer);
        if (hr >= 0 && rawBuffer != IntPtr.Zero)
        {
            InteropTrace.OnAlloc(rawBuffer, "ExtractDecodedVideoPacket:rawBuffer");
            try
            {
                var gpu = MfDxgiTextureExtractor.TryExtract(rawBuffer, width, height, PixelFormat.NV12, out int exHr);
                if (gpu is not null)
                {
                    _videoZeroCopyFrames++;
                    if (!_loggedVideoPathOnce)
                    {
                        _loggedVideoPathOnce = true;
                        _logger.LogInformation(
                            "[MF-D3D] 零拷贝命中：SourceReader 直出 DXGI 纹理 {W}x{H} NV12 —— 解码→上屏全程显存，无系统内存往返",
                            width, height);
                    }
                    // 纹理所有权交给 packet（下游 MFVideoDecoder 用 TakeDecodedFrameResource 移交给 VideoFrame）
                    return new MediaPacket(streamIndex, ReadOnlyMemory<byte>.Empty, ts, dur, keyFrame,
                        width: width, height: height, decodedFrameResource: gpu);
                }

                if (!_loggedVideoPathOnce)
                {
                    _loggedVideoPathOnce = true;
                    _logger.LogWarning(
                        "[MF-D3D] 样本 buffer 非 DXGI（QI/GetResource HRESULT=0x{HR:X8}）：解码输出落在系统内存。" +
                        "回落 NV12 CPU 直通（仍省掉一次 MFT 解码）。常见成因是 IGpuDeviceContext 未提供 D3D11 设备、" +
                        "或 SET_D3D_MANAGER 时序不对；零拷贝本身由 DXGI 管理器绑定生效后即可达成。", exHr);
                }

                // 路径(1)-A：IMF2DBuffer2 真值行跨度紧凑化（CPU 回落场景）
                //   IMFDXGIBuffer 失败后样本落在系统内存，实际 pitch 常按 256 字节对齐（典型 1080 到 1280）。
                //   ConvertToContiguousBuffer 把整段当 1D 摊平，
                //   但 IMFMediaBuffer.GetCurrentLength 返回的是 MFT 内部 allocate 的整段长度（含尾部对齐 padding），
                //   反推 stride/codedH 必错 -> 紧凑拷贝时 UV 平面偏移错位 -> 画面下半段色度错行/横纹。
                //   正确做法：QI IMF2DBuffer2，Lock2D 取真值 pitch + scanline0，逐行拷成紧凑布局。
                //   若 Lock2D 失败（极少见：旧版 MFT 不实现 2D 路径），再走路径(2) ConvertToContiguousBuffer 兜底。
                int hr2d = Marshal.QueryInterface(rawBuffer, in MFConstants.IID_IMF2DBuffer2, out IntPtr b2d);
                if (hr2d >= 0 && b2d != IntPtr.Zero)
                {
                    InteropTrace.OnAlloc(b2d, "ExtractDecodedVideoPacket:b2d");
                    try
                    {
                        var lock2d = MfVTable.Get<IMF2DBuffer2_Lock2D>(b2d, 0);  // 槽 3 -> slotIndex 0（mfobjects.h:1687）
                        var unlock2d = MfVTable.Get<IMF2DBuffer2_Unlock2D>(b2d, 1);  // 槽 4 -> slotIndex 1（mfobjects.h:1694）
                        int hrLock = lock2d(b2d, out IntPtr scanline0, out int rawPitch);
                        if (hrLock >= 0 && scanline0 != IntPtr.Zero && rawPitch != 0)
                        {
                            try
                            {
                                int pitch = rawPitch < 0 ? -rawPitch : rawPitch;   // NV12 顶到底，pitch 应正；防御性取绝对值
                                if (pitch < width)
                                {
                                    // 异常：pitch < display width 则 越界读，必丢帧
                                    if (!_loggedVideo2DPathOnce)
                                    {
                                        _loggedVideo2DPathOnce = true;
                                        _logger.LogWarning(
                                            "[MF-D3D] IMF2DBuffer2.Lock2D 返回 pitch={P} < display={W}，布局异常 ⇒ 丢帧、走路径(2)兜底",
                                            pitch, width);
                                    }
                                }
                                else
                                {
                                    int dstLen = width * height * 3 / 2;
                                    byte[] data2d = new byte[dstLen];

                                    // Y 平面：height 行，每行 width 字节，按真值 pitch 步进取
                                    //   用 IntPtr.Add 替代 IntPtr+long（.NET 10 IntPtr 无 operator+(IntPtr, long)）
                                    //   所有偏移对 1080x1920 NV12（pitch小于等于1088）都在 int 范围内，绝不上溢。
                                    for (int y = 0; y < height; y++)
                                        Marshal.Copy(IntPtr.Add(scanline0, y * pitch), data2d, y * width, width);

                                    // UV 平面：紧接 Y 平面之后；UV 高 = displayHeight/2；每行 width 字节（U/V 交错）
                                    int uvRows = height / 2;
                                    int srcUvStart = height * pitch;
                                    for (int y = 0; y < uvRows; y++)
                                        Marshal.Copy(IntPtr.Add(scanline0, srcUvStart + y * pitch),
                                            data2d, width * height + y * width, width);

                                    if (!_loggedVideo2DPathOnce)
                                    {
                                        _loggedVideo2DPathOnce = true;
                                        // 对齐值须运行时推断，不可硬编「16 对齐」：GPU 行距对齐随驱动而异（可能 256B 对齐），
                                        //    远大于软件 MFT 惯用的 16B 对齐（1080 到 1088）。pitch 带 GPU 行距对齐痕迹，
                                        //    本身就是「硬解确已发生、只是最后一步被读回系统内存」的物证。
                                        int alignGuess =
                                            pitch % 256 == 0 ? 256 : pitch % 128 == 0 ? 128 :
                                            pitch % 64 == 0 ? 64 : pitch % 32 == 0 ? 32 :
                                            pitch % 16 == 0 ? 16 : 1;
                                        _logger.LogInformation(
                                            "[MF-D3D] CPU 回落：IMF2DBuffer2.Lock2D 拿到真值 pitch={P}（display={W}，驱动行距对齐≈{Align}B，填充 {Pad}B/行）" +
                                            " → 逐行拷成紧凑 {Total}B，路径(2) ConvertToContiguousBuffer 跳过（不再依赖 curLen 反推）。" +
                                            "pitch 带 GPU 对齐痕迹 ⇒ 硬解确已发生，仅输出落到了系统内存",
                                            pitch, width, alignGuess, pitch - width, dstLen);
                                    }

                                    _videoCpuFrames++;
                                    return new MediaPacket(streamIndex, data2d, ts, dur, keyFrame,
                                        width: width, height: height, stride: width);
                                }
                            }
                            finally
                            {
                                int hrUn = unlock2d(b2d);
                                if (hrUn < 0)
                                    _logger.LogWarning("[MF-D3D] IMF2DBuffer2.Unlock2D 失败 HRESULT=0x{HR:X8}", hrUn);
                            }
                        }
                        else if (!_loggedVideo2DPathOnce)
                        {
                            _loggedVideo2DPathOnce = true;
                            _logger.LogWarning(
                                "[MF-D3D] IMF2DBuffer2 QI 成功但 Lock2D 失败 hr=0x{HR:X8} scanline0={Sl} pitch={P} → 路径(2)兜底",
                                hrLock, scanline0, rawPitch);
                        }
                    }
                    finally
                    {
                        InteropTrace.ReleaseComPtr(b2d, "ExtractDecodedVideoPacket:b2d");
                    }
                }
            }
            finally
            {
                InteropTrace.ReleaseComPtr(rawBuffer, "ExtractDecodedVideoPacket:rawBuffer");
            }
        }
        else if (!_loggedVideoPathOnce)
        {
            _loggedVideoPathOnce = true;
            _logger.LogWarning("[MF-D3D] GetBufferByIndex(0) 失败 HRESULT=0x{HR:X8}，回落 ConvertToContiguousBuffer", hr);
        }

        // 路径(2)：NV12 CPU 直通（ConvertToContiguousBuffer = 绝对槽 41 -> slotIndex 38）
        hr = MfVTable.Get<IMFSample_ConvertToContiguousBuffer>(samplePtr, 38)(samplePtr, out IntPtr bufferPtr);
        if (hr < 0 || bufferPtr == IntPtr.Zero)
        {
            _logger.LogWarning("[MF-D3D] 已解码视频样本 ConvertToContiguousBuffer 失败: HRESULT=0x{HR:X8}", hr);
            return null;
        }

        InteropTrace.OnAlloc(bufferPtr, "ExtractDecodedVideoPacket:bufferPtr");
        byte[] data;
        try
        {
            var lockDel = MfVTable.Get<IMFMediaBuffer_Lock>(bufferPtr, 0);
            var unlockDel = MfVTable.Get<IMFMediaBuffer_Unlock>(bufferPtr, 1);
            hr = InteropTrace.LockBuffer(bufferPtr, lockDel, out IntPtr dataPtr, out _, out uint curLen,
                "ExtractDecodedVideoPacket:IMFMediaBuffer.Lock");

            // COM 配对原则：Unlock 只能与【成功的】Lock 配对，且恰好一次。Lock 失败绝不 Unlock
            //    （2D/DXGI 临时拷贝实现的 Unlock 会回拷+释放临时区 则 未 Lock 即调用 = 野指针写）。
            if (hr < 0)
            {
                _logger.LogWarning("[MF-D3D] 已解码视频样本 Lock 失败: HRESULT=0x{HR:X8}（未 Unlock，符合配对规范）", hr);
                return null;
            }

            try
            {
                if (curLen == 0 || dataPtr == IntPtr.Zero)
                    return null; // 空缓冲：按流 tick 处理

                data = new byte[curLen];
                Marshal.Copy(dataPtr, data, 0, (int)curLen);
            }
            finally
            {
                InteropTrace.UnlockBuffer(bufferPtr, unlockDel, "ExtractDecodedVideoPacket:IMFMediaBuffer.Unlock");
            }
        }
        finally
        {
            InteropTrace.ReleaseComPtr(bufferPtr, "ExtractDecodedVideoPacket:bufferPtr");
        }

        // 行跨度：优先协商期回读的 MF_MT_DEFAULT_STRIDE；缺失时按 buffer 实长反推（NV12 总行数 = height*3/2）。
        // 反推值 < width 说明布局假定破产 则 置 0 交由下游按紧凑处理并留证，绝不静默按错误 stride 逐行拷贝。
        int stride = _decodedVideoStride;
        if (stride <= 0)
        {
            int totalRows = height * 3 / 2;
            int derived = totalRows > 0 ? data.Length / totalRows : 0;
            stride = derived >= width ? derived : 0;
        }

        _videoCpuFrames++;
        return new MediaPacket(streamIndex, data, ts, dur, keyFrame,
            width: width, height: height, stride: stride);
    }
}