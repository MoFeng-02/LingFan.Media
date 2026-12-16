using System.Runtime.CompilerServices;
using LingFan.Media.Abstractions;
using LingFan.Media.Apple.Shared;

namespace LingFan.Media.Backends.Apple.Decoders;

/// <summary>
/// 解码通路分部：压缩包喂入、VTDecompressionSession 同步解码回调与 CVPixelBuffer 软件帧拷贝。
/// </summary>
internal sealed unsafe partial class AppleVideoDecoder
{
    private void FeedAndDecode()
    {
        while (_pendingInput.Count > 0)
        {
            var pkt = _pendingInput.Dequeue();
            try
            {
                DecodeOne(pkt);
            }
            finally
            {
                pkt.Dispose();
            }
        }
        if (_fallbackPending) ApplySoftwareFallback();
    }

    private void DecodeOne(MediaPacket pkt)
    {
        // 诊断档：仅喂关键帧（参考帧相关性对照；输出不连续属预期）
        if (s_diagIdrOnly && !pkt.KeyFrame)
        {
            Console.WriteLine($"[VT-DIAG] idr-only 档: 跳过非关键帧 pts={pkt.Timestamp.TotalSeconds:F3} len={pkt.Data.Length}");
            return;
        }

        byte[] data = pkt.Data.ToArray();
        if (data.Length == 0) return;
        CacheGopPacket(data, pkt.Timestamp, pkt.Duration, pkt.KeyFrame);
        DecodeBytesCore(data, pkt.Timestamp, pkt.Duration, pkt.KeyFrame);
    }

    /// <summary>把一帧长度前缀压缩样本经 CMBlockBuffer/CMSampleBuffer 送入当前 VT 会话同步解码。</summary>
    /// <param name="data">压缩样本数据（长度前缀 NAL）。</param>
    /// <param name="timestamp">呈现时间戳。</param>
    /// <param name="duration">帧时长。</param>
    /// <param name="keyFrame">是否为关键帧（随 sourceFrameRefCon 回传）。</param>
    private void DecodeBytesCore(byte[] data, TimeSpan timestamp, TimeSpan duration, bool keyFrame)
    {
        // 同步解码：回调在 DecodeFrame 内触发，借实例字段把当前包时间戳带给回调
        _currentPts = timestamp;
        _currentDur = duration;
        _currentKey = keyFrame;

        int total = data.Length;
        if (total == 0) return;

        fixed (byte* p = data)
        {
            // structureAllocator=Default（须分配 CMBlockBuffer 结构）；blockAllocator=Null（数据块借入托管内存不拷贝，合法用法）
            int st = AppleRuntime.CMBlockBufferCreateWithMemoryBlock(
                nint.Zero, (nint)p, (nuint)total, AppleRuntime.kCFAllocatorNull,
                nint.Zero, 0, (nuint)total, 0, out nint blockBuffer);
            if (st != AppleRuntime.noErr || blockBuffer == nint.Zero) return;

            try
            {
                var timing = new AppleRuntime.CMSampleTimingInfo
                {
                    duration = AppleRuntime.CMTime.FromTicks(duration.Ticks),
                    presentationTimeStamp = AppleRuntime.CMTime.FromTicks(timestamp.Ticks),
                    // 诊断档 DTS=1：填 PTS 同值（无 B 帧素材两者本就相等），排除 Invalid DTS 校验路径
                    decodeTimeStamp = s_diagDts
                        ? AppleRuntime.CMTime.FromTicks(timestamp.Ticks)
                        : AppleRuntime.CMTime.Invalid(),
                };
                long size = total;
                int st2;
                nint sbuf;
                unsafe
                {
                    var tp = &timing;
                    var sp = &size;
                    st2 = AppleRuntime.CMSampleBufferCreateReady(
                        nint.Zero, blockBuffer, _formatDescription, // allocator=Default（Null 不分配内存，Create 系必失败）
                        (nint)1, (nint)1, (nint)tp, (nint)1, (nint)sp, out sbuf);
                }
                if (st2 != AppleRuntime.noErr || sbuf == nint.Zero) return;

                try
                {
                    // 默认 flags=0：回调在返回前同步触发（Apple 文档保证）。
                    // 诊断档 ASYNC=1：异步标志 + 逐帧排空（保持「调用返回时帧已就绪」语义，走会话异步内部路径）。
                    uint flags = s_diagAsync ? AppleRuntime.kVTDecodeFrame_EnableAsynchronousDecompression : 0u;
                    // sourceFrameRefCon 只回传该包是否关键帧：解码器可能延迟若干包才吐出一帧，
                    // 回调到达时的 _currentKey 属于当前喂入的包，不是产出该帧的包。
                    nint refCon = keyFrame ? (nint)1 : nint.Zero;
                    _ = AppleRuntime.VTDecompressionSessionDecodeFrame(_session, sbuf, flags, refCon, nint.Zero);
                    if (s_diagAsync)
                    {
                        int wst = AppleRuntime.VTDecompressionSessionWaitForAsynchronousFrames(_session);
                        Console.WriteLine($"[VT-DIAG] waitAsync-end status={wst} callbacks={Interlocked.Read(ref _callbackCount)}");
                    }
                }
                finally
                {
                    AppleRuntime.CFRelease(sbuf);
                }
            }
            finally
            {
                AppleRuntime.CFRelease(blockBuffer);
            }
        }
    }

    /// <remarks>UnmanagedCallersOnly 回调内任何托管异常穿透原生边界即 SIGABRT——全体 try/catch 兜底。</remarks>
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnDecompressed(nint refCon, nint sourceFrameRefCon, int status, uint infoFlags,
        nint imageBuffer, AppleRuntime.CMTime pts, AppleRuntime.CMTime dur)
    {
        try
        {
            if (refCon == nint.Zero) return;
            var dec = GCHandle.FromIntPtr(refCon).Target as AppleVideoDecoder;
            dec?.OnFrameDecoded(sourceFrameRefCon, status, imageBuffer, pts, dur);
        }
        catch (Exception)
        {
            // 此处必须吞掉异常，否则托管异常穿透 UnmanagedCallersOnly 回调边界导致进程中止。
        }
    }

    private void OnFrameDecoded(nint sourceFrameRefCon, int status, nint imageBuffer,
        AppleRuntime.CMTime cmPts, AppleRuntime.CMTime cmDur)
    {
        // imageBuffer 是 session 借出的引用（回调期间有效）：软拷贝后丢弃；
        // 零拷贝路径须 CFRetain 取得自有引用（钉住解码池缓冲，随帧资源生命周期释放）。
        Interlocked.Increment(ref _callbackCount);
        if (status != AppleRuntime.noErr || imageBuffer == nint.Zero)
        {
            return;
        }

        // 诊断档 NO_COPY=1：只计数不触碰像素（区分「回调内拷贝段崩溃」与「VT 内部崩溃」；不出帧属预期）
        if (s_diagNoCopy)
        {
            Console.WriteLine($"[VT-DIAG] no-copy 档: 回调计数={Interlocked.Read(ref _callbackCount)}（不拷贝不出帧）");
            return;
        }

        // 回调参数是产出帧自身的呈现时间戳与时长，异步档下与当前喂入包的 _currentPts 可能不同；
        // 取回调值，缺失时才回退到喂入包的时间信息。
        TimeSpan pts = _currentPts;
        TimeSpan dur = _currentDur;
        bool key = _currentKey;
        if ((cmPts.flags & 1u) != 0 && cmPts.timescale > 0)
        {
            pts = TimeSpan.FromSeconds(cmPts.ToSeconds());
            key = sourceFrameRefCon != nint.Zero;
            if ((cmDur.flags & 1u) != 0 && cmDur.timescale > 0)
                dur = TimeSpan.FromSeconds(cmDur.ToSeconds());
        }

        // 软件回落重放：已交付过的帧不重复交付（水位随 ReadOutput 推进）。
        if (_softwareFallbackActive && pts <= _lastDeliveredPts) return;

        // 硬件解码输出在部分虚拟化显卡上会偶发空亮度帧（亮度平面全零、色度残影）：
        // 交付前抽检，命中即丢弃该帧并触发本会话软件解码回落。
        if (_zeroCopyActive && _usingHardwareDecoder && IsBlankLumaFrame(imageBuffer))
        {
            _blankFrameCount++;
            _fallbackPending = true;
            return;
        }

        VideoFrame? frame = null;
        if (_zeroCopyActive)
            frame = TryZeroCopyFrame(imageBuffer, pts, dur, key);
        frame ??= CopyToSoftwareFrame(imageBuffer, pts, dur, key);

        if (frame is not null)
        {
            if (frame.Resource is IGpuTextureResource) Interlocked.Increment(ref _gpuFrames);
            else Interlocked.Increment(ref _cpuFrames);
            PushFrameOrdered(frame);
        }
    }

    /// <summary>
    /// 零拷贝出帧：retain CVPixelBuffer -> 中立帧资源钉扎 -> 经 IGpuFrameProducer 导入 IOSurface。
    /// 任一步失败返回 null（调用方回落软拷贝）；失败路径已得引用在此回收，不泄漏。
    /// </summary>
    private VideoFrame? TryZeroCopyFrame(nint imageBuffer, TimeSpan pts, TimeSpan dur, bool key)
    {
        nint ioSurface = AppleRuntime.CVPixelBufferGetIOSurface(imageBuffer);
        if (ioSurface == nint.Zero) return null; // 非 IOSurface-backed（属性字典未生效等），回落

        uint fmt = AppleRuntime.CVPixelBufferGetPixelFormatType(imageBuffer);
        PixelFormat pf = fmt switch
        {
            _ when fmt == AppleRuntime.kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange
                || fmt == AppleRuntime.kCVPixelFormatType_420YpCbCr8BiPlanarFullRange => PixelFormat.NV12,
            _ when fmt == AppleRuntime.kCVPixelFormatType_32BGRA => PixelFormat.BGRA32,
            _ => PixelFormat.YUV420P, // 未知格式：让软拷贝路径处理/丢弃
        };
        if (pf == PixelFormat.YUV420P) return null;

        int w = (int)AppleRuntime.CVPixelBufferGetWidth(imageBuffer);
        int h = (int)AppleRuntime.CVPixelBufferGetHeight(imageBuffer);

        // retain 取得自有 +1（session 回调引用仅回调期间有效；帧要活到管线消费完）
        nint retained = AppleRuntime.CFRetain(imageBuffer);
        var owner = new GPUShare.Apple.CVPixelBufferResource(retained, w, h, pf);

        var source = new GpuFrameImportSource
        {
            Kind = GpuFrameImportKind.IOSurface,
            Handle = ioSurface,
            Width = w,
            Height = h,
            Format = pf,
            LifetimeOwner = owner, // 所有权转移给生产者：失败其释放，成功挂接纹理寿命
        };
        if (_gpuProducer!.TryImport(source, out var gpuTex) && gpuTex is not null)
        {
            return new VideoFrame(w, h, pf, gpuTex, pts, dur, key);
        }

        // TryImport 失败契约：生产者已释放 LifetimeOwner，此处不得再释放
        return null;
    }

    private VideoFrame? CopyToSoftwareFrame(nint imageBuffer, TimeSpan pts, TimeSpan dur, bool key)
    {
        uint fmt = AppleRuntime.CVPixelBufferGetPixelFormatType(imageBuffer);
        int w = (int)AppleRuntime.CVPixelBufferGetWidth(imageBuffer);
        int h = (int)AppleRuntime.CVPixelBufferGetHeight(imageBuffer);

        // 诊断档 READONLY=1：只读锁（允许共享读，走不同 CV 内部路径）；解锁标志须与锁定一致
        nuint lockFlags = s_diagReadOnly ? (nuint)AppleRuntime.kCVPixelBufferLock_ReadOnly : 0u;
        int lockSt = AppleRuntime.CVPixelBufferLockBaseAddress(imageBuffer, lockFlags);
        if (lockSt != AppleRuntime.noErr)
        {
            return null;
        }
        try
        {
            if (fmt == AppleRuntime.kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange
                || fmt == AppleRuntime.kCVPixelFormatType_420YpCbCr8BiPlanarFullRange)
            {
                int yStride = (int)AppleRuntime.CVPixelBufferGetBytesPerRowOfPlane(imageBuffer, 0);
                int uvStride = (int)AppleRuntime.CVPixelBufferGetBytesPerRowOfPlane(imageBuffer, 1);
                nint yPtr = AppleRuntime.CVPixelBufferGetBaseAddressOfPlane(imageBuffer, 0);
                nint uvPtr = AppleRuntime.CVPixelBufferGetBaseAddressOfPlane(imageBuffer, 1);

                int ySize = w * h;
                int uvSize = w * h / 2;
                var res = new SoftwareFrameResource(w, h, PixelFormat.NV12, ySize + uvSize);
                Span<byte> dst = res.Data.Span;
                for (int r = 0; r < h; r++)
                    new ReadOnlySpan<byte>((void*)(yPtr + r * yStride), w).CopyTo(dst.Slice(r * w, w));
                for (int r = 0; r < h / 2; r++)
                    new ReadOnlySpan<byte>((void*)(uvPtr + r * uvStride), w).CopyTo(dst.Slice(ySize + r * w, w));

                return new VideoFrame(w, h, PixelFormat.NV12, res, pts, dur, key);
            }

            if (fmt == AppleRuntime.kCVPixelFormatType_32BGRA)
            {
                int stride = (int)AppleRuntime.CVPixelBufferGetBytesPerRow(imageBuffer);
                nint basePtr = AppleRuntime.CVPixelBufferGetBaseAddress(imageBuffer);
                int size = w * h * 4;
                var res = new SoftwareFrameResource(w, h, PixelFormat.BGRA32, size);
                Span<byte> dst = res.Data.Span;
                for (int r = 0; r < h; r++)
                    new ReadOnlySpan<byte>((void*)(basePtr + r * stride), w * 4).CopyTo(dst.Slice(r * w * 4, w * 4));

                return new VideoFrame(w, h, PixelFormat.BGRA32, res, pts, dur, key);
            }

            _logger.LogWarning("[APPLE-VID] 不支持的 CVPixelBuffer 像素格式 0x{Format:X}，丢弃帧", fmt);
            return null;
        }
        finally
        {
            AppleRuntime.CVPixelBufferUnlockBaseAddress(imageBuffer, lockFlags);
        }
    }
}
