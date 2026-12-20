using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.MediaFoundation.Concurrency;
using LingFan.Media.Backends.MediaFoundation.Interop;
using Vortice.Direct3D11;
using Vortice.DXGI;
using LingFan.Media.GPUShare.D3D11;

namespace LingFan.Media.Backends.MediaFoundation.Decoders;

// MFVideoDecoder 的样本提取职责段（部分类，按职责拆分，编译期等价）。
// IMFSample -> VideoFrame（GPU 纹理提取 / CPU 拷贝）与非 DXGI 缓冲诊断；输出协商在 Output 主段。
internal sealed partial class MFVideoDecoder
{
    /// <summary>从输出 sample 提取 NV12 数据并构建 <see cref="VideoFrame"/>（接管并释放 sample 引用）。</summary>
    private unsafe VideoFrame? ExtractFrame(IntPtr sample, MediaPacket sourcePacket)
    {
        try
        {
            // 时间戳优先从输出 sample 读（B 帧重排后输出顺序 不等于 输入顺序）；失败回退输入 packet
            var ts = sourcePacket.Timestamp;
            var dur = sourcePacket.Duration;
            var getTime = MfVTable.Get<IMFSample_GetSampleTime>(sample, 32);     // IMFAttributes(30) + 2
            var getDur = MfVTable.Get<IMFSample_GetSampleDuration>(sample, 34);  // IMFAttributes(30) + 4
            if (getTime(sample, out long sampleTime) >= 0)
            {
                ts = TimeSpan.FromTicks(sampleTime);
                _lastFramePts = ts;
            }
            else if (_lastFramePts != TimeSpan.Zero)
            {
                // DRAIN/重排帧时间戳缺失：用上一成功帧 PTS + Duration 递增外推，禁用 0
                // （否则末段帧 PTS=0，delta 巨负，必然被 Drop，造成尾帧丢失）。
                ts = _lastFramePts + _lastFrameDur;
                _lastFramePts = ts;
            }
            if (getDur(sample, out long sampleDur) >= 0 && sampleDur > 0)
            {
                dur = TimeSpan.FromTicks(sampleDur);
                _lastFrameDur = dur;
            }

            // DXVA 零拷贝路径：必须用 GetBufferByIndex 取 sample 原始 buffer，再 QI IMFDXGIBuffer。
            // 绝不能改用 ConvertToContiguousBuffer：其契约就是「把 sample 合并并读回到连续系统内存」，
            //    永远返回 CPU buffer、绝不可能承载 DXGI 纹理——用 ConvertToContiguousBuffer 做零拷贝在原理上注定失败。
            // vtable 槽位（IMFSample 第 8 方法，与 ConvertToContiguousBuffer=38 / AddBuffer=39 的序号自洽）：
            //   GetBufferByIndex = 绝对 40 -> slotIndex 37
            IntPtr rawBuffer = IntPtr.Zero;
            if (_dxvaActive)
            {
                var getBuffer = MfVTable.Get<IMFSample_GetBufferByIndex>(sample, 37);
                int hrRaw = getBuffer(sample, 0, out rawBuffer);
            if (hrRaw >= 0 && rawBuffer != IntPtr.Zero)
            {
                var gpu = TryExtractGpuTexture(rawBuffer, out IDisposable? lifetimeOwner);
                    if (gpu is not null)
                    {
                        System.Threading.Interlocked.Increment(ref _gpuZeroCopyFrames);
                        // rawBuffer 是 IMFMediaBuffer 自身的引用（GetBufferByIndex 已 AddRef），纹理引用由 gpu 持有。
                        InteropTrace.ReleaseComPtr(rawBuffer, "ExtractFrame:dxva-rawBuffer");
                        return new VideoFrame(_width, _height, PixelFormat.NV12, gpu, ts, dur, sourcePacket.KeyFrame, dataOwner: lifetimeOwner);
                    }
                    // 原始 buffer 非 DXGI（或 GetResource 失败）：释放 rawBuffer，回落 ConvertToContiguousBuffer 软解。
                    InteropTrace.ReleaseComPtr(rawBuffer, "ExtractFrame:dxva-rawBuffer-fallback");
                    rawBuffer = IntPtr.Zero;
                }
                else
                {
                    _logger.LogWarning("GetBufferByIndex(0) 失败，HRESULT=0x{HR:X8}，回落 ConvertToContiguousBuffer", hrRaw);
                    rawBuffer = IntPtr.Zero;
                }
            }

            // 软解拷贝路径：输出数据可能分散在多个 buffer，ConvertToContiguousBuffer 合并并读回系统内存。
            // IMFSample 槽位：ConvertToContiguousBuffer = 绝对 41 -> slotIndex 38
            // （IMFAttributes 恰 30 方法，IMFSample 第 9 方法）
            var toContig = MfVTable.Get<IMFSample_ConvertToContiguousBuffer>(sample, 38);
            int hr = toContig(sample, out IntPtr outBuffer);
            if (hr < 0 || outBuffer == IntPtr.Zero)
                return null;

            try
            {
                var lockDel = MfVTable.Get<IMFMediaBuffer_Lock>(outBuffer, 0);
                var unlockDel = MfVTable.Get<IMFMediaBuffer_Unlock>(outBuffer, 1);
                var getLen = MfVTable.Get<IMFMediaBuffer_GetCurrentLength>(outBuffer, 2);

                getLen(outBuffer, out uint currentLength);
                if (currentLength == 0)
                    return null;

                // 确保尺寸已知（首帧 STREAM_CHANGE 后刚协商出）
                if (_width <= 0 || _height <= 0)
                    TryReadOutputDimensions();
                if (_width <= 0 || _height <= 0)
                {
                    _logger.LogWarning("MF 解码输出尺寸未知，跳过该帧。");
                    return null;
                }

                // COM 配对原则（与 MFDemuxer.ExtractPacket 同构）：
                //    IMFMediaBuffer.Unlock 只能与【成功的】Lock 配对，且恰好一次。
                //    下方「Lock -> 拷贝 -> Unlock」整体置于【嵌套 try】，所有提前 return
                //    （currentLength==0 / 尺寸未知 / Lock 失败）都发生在进入该嵌套 try 之前，
                //    故绝不会触发 Unlock。未 Lock 即 Unlock 在 2D/DXGI 临时拷贝实现里会野指针写，
                //    滞后至下次 CLR 堆操作才以原生堆损坏暴露。
                //    错误链：经 InteropTrace 记录并（严格模式）校验 Lock/Unlock 配对。
                hr = InteropTrace.LockBuffer(outBuffer, lockDel, out IntPtr pData, out _, out _,
                    "ExtractFrame:IMFMediaBuffer.Lock");
                if (hr < 0)
                {
                    _logger.LogWarning("IMFMediaBuffer.Lock 失败: HRESULT=0x{HR:X8}（未 Unlock，符合配对规范）", hr);
                    return null;
                }
                SoftwareFrameResource resource;
                try
                {
                    var src = new ReadOnlySpan<byte>((void*)pData, (int)currentLength);

                    // 源行跨度解析：优先协商属性 MF_MT_DEFAULT_STRIDE；缺失时只接受可验证的
                    // 紧凑布局（buffer 实长恰为 codedW*codedH*3/2）。不可验证 -> 拒帧（fail-closed），
                    // 绝不按臆断 stride 逐行拷贝产出斜条纹坏帧。
                    int stride = MFNv12Layout.ResolveStride(_sourceStride, _codedWidth, _codedHeight, currentLength);

                    // 首帧布局诊断：把「显示尺寸 / 编码尺寸 / 属性与解析 stride / MF 源 buffer 真实长度」一次性摊开。
                    if (!_loggedLayoutOnce)
                    {
                        _loggedLayoutOnce = true;
                        _logger.LogInformation(
                            "[NV12-LAYOUT] display={W}x{H} coded={CW}x{CH} MF源buffer={Len}B | 属性stride={Attr} 解析stride={Stride} | 路径={Path}",
                            _width, _height, _codedWidth, _codedHeight, currentLength,
                            _sourceStride, stride,
                            stride == 0 ? "拒帧(布局不可验证)"
                                : stride == _codedWidth && _codedWidth == _width && _codedHeight == _height
                                    ? "整块拷贝" : "逐行拷贝");

                        // 显示孔径偏移诊断：不臆断偏移为 0，同时打印实际值与原始 blob。
                        int gapX = _codedWidth - _width;
                        int gapY = _codedHeight - _height;
                        string offVerdict = _apertureOffsetX == 0 && _apertureOffsetY == 0
                            ? (gapX > 0 && gapX % 2 == 0 && _apertureOffsetX == 0
                                ? "偏移=0（裁剪全在右/下边）"
                                : "偏移=0")
                            : $"偏移非零 → 旧代码从(0,0)起裁会整体平移 {_apertureOffsetX}列/{_apertureOffsetY}行";
                        _logger.LogInformation(
                            "[APERTURE] OffsetX={OX} OffsetY={OY} | 编码-显示差 宽={GX} 高={GY} | blob16B={Hex} | {Verdict}",
                            _apertureOffsetX, _apertureOffsetY, gapX, gapY,
                            _apertureBlobHex ?? "(未取到)", offVerdict);

                        // 把【裁剪之前】的完整 coded 帧落盘，即可直接肉眼/数值确认真实画面从第几列开始，
                        // 无需 ffmpeg 等外部解码器对照。
                        MFCodedFrameDump.TryDump(src, _codedWidth, _codedHeight, _width, _height,
                            _apertureOffsetX, _apertureOffsetY, _logger);
                    }

                    if (stride == 0)
                    {
                        if (!_loggedStrideRejectOnce)
                        {
                            _loggedStrideRejectOnce = true;
                            _logger.LogWarning(
                                "MF NV12 源布局不可验证（属性stride={Attr} buffer实长={Len} coded={CW}x{CH}）：拒绝提取帧，避免行错位坏帧",
                                _sourceStride, currentLength, _codedWidth, _codedHeight);
                        }
                        return null;
                    }

                    // 统一拷贝到紧凑显示布局（stride=显示宽）：整块/裁剪/去行填充均由纯函数按真实 stride 处理。
                    int dstLen = _width * _height * 3 / 2;
                    resource = new SoftwareFrameResource(_width, _height, PixelFormat.NV12, dstLen);
                    if (!MFNv12Layout.TryCopyToCompact(src, stride, _codedWidth, _codedHeight,
                            _width, _height, _apertureOffsetX, _apertureOffsetY, resource.Data.Span))
                    {
                        resource.Dispose();
                        if (!_loggedStrideRejectOnce)
                        {
                            _loggedStrideRejectOnce = true;
                            _logger.LogWarning(
                                "MF NV12 源缓冲不足以承载声明布局（stride={Stride} buffer实长={Len} coded={CW}x{CH}）：拒绝提取帧",
                                stride, currentLength, _codedWidth, _codedHeight);
                        }
                        return null;
                    }
                }
                finally
                {
                    InteropTrace.UnlockBuffer(outBuffer, unlockDel, "ExtractFrame:IMFMediaBuffer.Unlock");
                }

                System.Threading.Interlocked.Increment(ref _cpuFallbackFrames);
                return new VideoFrame(_width, _height, PixelFormat.NV12, resource, ts, dur, sourcePacket.KeyFrame);
            }
            finally
            {
                InteropTrace.ReleaseComPtr(outBuffer, "ExtractFrame:outBuffer");
            }
        }
        finally
        {
            InteropTrace.ReleaseComPtr(sample, "ExtractFrame:sample");
        }
    }
}
