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

                    // 首帧布局诊断：把「显示尺寸 / 编码尺寸 / MF 源 buffer 真实长度」一次性摊开。
                    // 关键判据——currentLength 是否等于 codedW*codedH*3/2：
                    //   相等 -> 下方裁剪路径的「源 stride == codedWidth」假定成立；
                    //   不等 -> 假定破产，逐行拷贝会渐进错位（斜条纹/花屏）。
                    if (!_loggedLayoutOnce)
                    {
                        _loggedLayoutOnce = true;
                        bool cropPath = !(_codedWidth <= 0 || (_codedWidth == _width && _codedHeight == _height));
                        long codedLen = (long)_codedWidth * _codedHeight * 3 / 2;
                        long compactLen = (long)_width * _height * 3 / 2;
                        int uvRows = _codedHeight * 3 / 2;
                        int derivedStride = uvRows > 0 ? (int)(currentLength / (uint)uvRows) : 0;
                        _logger.LogInformation(
                            "[NV12-LAYOUT] display={W}x{H} coded={CW}x{CH} MF源buffer={Len}B | " +
                            "codedW*codedH*1.5={CodedLen}B compact={CompactLen}B | 按codedH推导源stride={S} | 路径={Path} | stride假定={Verdict}",
                            _width, _height, _codedWidth, _codedHeight, currentLength,
                            codedLen, compactLen, derivedStride,
                            cropPath ? "裁剪逐行" : "整块拷贝",
                            currentLength == codedLen ? "成立" : "破产");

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

                    if (_codedWidth <= 0 || (_codedWidth == _width && _codedHeight == _height))
                    {
                        // 编码尺寸即显示尺寸（或编码尺寸未知）：整块拷贝
                        resource = new SoftwareFrameResource(_width, _height, PixelFormat.NV12, (int)currentLength);
                        src.CopyTo(resource.Data.Span);
                    }
                    else
                    {
                        // 显示孔径裁剪：NV12 编码布局 = Y[codedWxcodedH] + UV[codedWxcodedH/2]，
                        // 逐行拷贝到紧凑的 display 布局（stride 假定 = codedWidth，MFT 输出 NV12 无额外行距）。
                        // 起点必须用 MFVideoArea.OffsetX/OffsetY，不得臆断为 0：
                        //    H.264 裁剪不只发生在右/下边，非对称裁剪（如 1920 宽裁到 1906，左右各去 7 列）
                        //    下若从 (0,0) 起裁，画面会整体平移，左边缘吃进编码填充（宏块边缘扩展）。
                        // UV 列偏移须对齐到偶数：NV12 的 UV 是 U,V 交错对，一对覆盖 2 列 Y。
                        int offX = _apertureOffsetX;
                        int offY = _apertureOffsetY;
                        int uvOffX = offX & ~1;      // 向下取偶
                        int uvOffY = offY / 2;

                        int dstLen = _width * _height * 3 / 2;
                        resource = new SoftwareFrameResource(_width, _height, PixelFormat.NV12, dstLen);
                        var dst = resource.Data.Span;
                        for (int y = 0; y < _height; y++)
                            src.Slice((offY + y) * _codedWidth + offX, _width).CopyTo(dst.Slice(y * _width, _width));
                        int srcUv = _codedWidth * _codedHeight;
                        int dstUv = _width * _height;
                        for (int y = 0; y < _height / 2; y++)
                            src.Slice(srcUv + (uvOffY + y) * _codedWidth + uvOffX, _width)
                               .CopyTo(dst.Slice(dstUv + y * _width, _width));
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
