using LingFan.Media.Abstractions;
using LingFan.Media.Apple.Shared;

namespace LingFan.Media.Backends.Apple.Decoders;

// AppleVideoDecoder 的会话构建职责段（部分类，按职责拆分，编译期等价）。
// 负责由参数集构建格式描述、像素缓冲属性与 VTDecompressionSession。
internal sealed unsafe partial class AppleVideoDecoder
{
    private void BuildSession(AvcConfig cfg, bool isHevc)
    {
        // 参数集顺序：H264=[SPS,PPS]；HEVC=[VPS,SPS,PPS]
        var allSets = isHevc
            ? cfg.Vps.Concat(cfg.Sps).Concat(cfg.Pps).ToList()
            : cfg.Sps.Concat(cfg.Pps).ToList();

        var handles = new GCHandle[allSets.Count];
        var ptrs = new nint[allSets.Count];
        var sizes = new nuint[allSets.Count];
        try
        {
            for (int i = 0; i < allSets.Count; i++)
            {
                handles[i] = GCHandle.Alloc(allSets[i], GCHandleType.Pinned);
                ptrs[i] = handles[i].AddrOfPinnedObject();
                sizes[i] = (nuint)allSets[i].Length;
            }

            nint fmtDesc;
            fixed (nint* pp = ptrs)
            fixed (nuint* ps = sizes)
            {
                // allocator 传 Zero（kCFAllocatorDefault）：kCFAllocatorNull 是「不分配内存」分配器，
                // 用于 Create 系 API 会致内部分配失败（kCMBaseObjectError_AllocationFailed）。
                int st = isHevc
                    ? AppleRuntime.CMVideoFormatDescriptionCreateFromHEVCParameterSets(
                        nint.Zero, (nuint)allSets.Count, (nint)pp, (nint)ps,
                        cfg.NalLengthSize, nint.Zero, out fmtDesc)
                    : AppleRuntime.CMVideoFormatDescriptionCreateFromH264ParameterSets(
                        nint.Zero, (nuint)allSets.Count, (nint)pp, (nint)ps,
                        cfg.NalLengthSize, out fmtDesc);
                if (st != AppleRuntime.noErr || fmtDesc == nint.Zero)
                    throw new NotSupportedException(
                        $"[APPLE-VID] CMVideoFormatDescription 创建失败 (status={st}, sets={allSets.Count}, " +
                        $"sps={cfg.Sps.Count}, pps={cfg.Pps.Count}, vps={cfg.Vps.Count}, nalLen={cfg.NalLengthSize}, " +
                        $"sps0Len={cfg.Sps.FirstOrDefault()?.Length ?? 0}, sps0Head={(cfg.Sps.Count > 0 && cfg.Sps[0].Length > 0 ? cfg.Sps[0][0] : -1)})。");
            }

            _formatDescription = fmtDesc;

            // 目标像素格式：NV12（VideoToolbox 默认）。零拷贝激活时要求 IOSurface-backed 输出
            // （IOSurfaceProperties 空字典），软拷贝路径不需要。
            nint destAttrs = AppleAvFoundation.CreatePixelBufferAttributes(
                AppleRuntime.kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange, iosurface: _zeroCopyActive,
                width: _settings.Width ?? 0, height: _settings.Height ?? 0, explicitSize: s_diagPoolSize);
            if (s_diagPoolSize)
                Console.WriteLine($"[VT-DIAG] pool-size 档: {_settings.Width}x{_settings.Height}");

            _gcHandle = GCHandle.Alloc(this);
            var cb = new AppleRuntime.VTDecompressionOutputCallbackRecord
            {
                // CMTime 按值声明：x86_64 的 C ABI 对超过 16 字节的结构体按内存传参，
                // 写成指针会在回调里把结构体首字段当地址解引用。
                decompressionOutputCallback =
                    (nint)(delegate* unmanaged[Cdecl]<nint, nint, int, uint, nint, AppleRuntime.CMTime, AppleRuntime.CMTime, void>)&OnDecompressed,
                decompressionOutputRefCon = GCHandle.ToIntPtr(_gcHandle),
            };

            int vst;
            unsafe
            {
                // 诊断档 FORCE_SW=1：会话规格禁用硬件加速解码器（kVTVideoDecoderSpecification_EnableHardwareAcceleratedVideoDecoder=false）
                nint spec = nint.Zero;
                if (s_diagForceSw)
                {
                    nint pool2 = AppleRuntime.objc_autoreleasePoolPush();
                    nint d = AppleRuntime.objc_msgSend(AppleRuntime.Class("NSMutableDictionary"), AppleRuntime.Sel("alloc"));
                    d = AppleRuntime.objc_msgSend(d, AppleRuntime.Sel("init")); // +1 自有，池弹出不影响
                    nint k = AppleRuntime.MakeNSString("EnableHardwareAcceleratedVideoDecoder");
                    nint v = AppleRuntime.objc_msgSend(AppleRuntime.Class("NSNumber"), AppleRuntime.Sel("numberWithBool:"), (byte)0);
                    AppleRuntime.objc_msgSend(d, AppleRuntime.Sel("setObject:forKey:"), v, k);
                    AppleRuntime.objc_autoreleasePoolPop(pool2);
                    spec = d;
                    Console.WriteLine("[VT-DIAG] force-sw 档: 禁用硬件加速解码器");
                }
                var cp = &cb;
                // 诊断档 NO_CALLBACK=1：不注册输出回调（outputCallback=NULL 合法；解码照常但无帧输出）。
                nint cbPtr = s_diagNoCallback ? nint.Zero : (nint)cp;
                if (s_diagNoCallback) Console.WriteLine("[VT-DIAG] no-callback 档: 会话不注册输出回调");
                vst = AppleRuntime.VTDecompressionSessionCreate(
                    nint.Zero, fmtDesc, spec, destAttrs, cbPtr, out _session); // allocator=Default（Null 分配器不分配内存，Create 系必失败）
                if (spec != nint.Zero) AppleRuntime.CFRelease(spec);
            }

            AppleRuntime.CFRelease(destAttrs); // session 已按需在内部 retain

            if (vst != AppleRuntime.noErr || _session == nint.Zero)
                throw new NotSupportedException($"[APPLE-VID] VTDecompressionSession 创建失败 (status={vst})。");
        }
        finally
        {
            foreach (var h in handles)
                if (h.IsAllocated) h.Free();
        }
    }
}
