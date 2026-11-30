using System.Runtime.InteropServices;

namespace LingFan.Media.Apple.Shared;

/// <summary>
/// AVFoundation / Foundation 托管助手（建 AVAsset / AVAssetReader / NSArray / NSDictionary / NSString 等）。
/// 全部消费 <see cref="AppleRuntime.objc_msgSend(nint, nint)"/> 等固定签名重载，不引入第二处 Apple 绑定。
/// </summary>
/// <remarks>
/// <para>对象所有权遵循 Cocoa 规则：<c>alloc</c>/<c>init</c> 返回 +1（调用方须 <see cref="Release"/>）；
/// property getter / 工厂方法返回 autoreleased，跨 autorelease 池边界使用前须 <see cref="Retain"/>。</para>
/// <para>所有构造类方法（Create*）均在 autorelease 池内构建，池外仅返回 +1 自有对象，避免无池环境（NativeAOT）逐帧泄漏。</para>
/// </remarks>
public static unsafe partial class AppleAvFoundation
{
    /// <summary>NSString* -> 托管字符串。</summary>
    public static string? AsString(nint ns) => AppleRuntime.GetString(ns);

    /// <summary>Retain（Cocoa +1）。</summary>
    public static nint Retain(nint obj) => AppleRuntime.objc_retain(obj);

    /// <summary>Release（Cocoa -1）。</summary>
    public static void Release(nint obj) => AppleRuntime.objc_release(obj);

    /// <summary>由地址（本地文件路径或 http(s) URL）创建 AVURLAsset（返回 +1 自有对象；失败返回 Zero）。</summary>
    /// <remarks>
    /// <para>AVFoundation 类惰性注册：纯 .NET 进程可能尚未加载 AVFoundation.framework，
    /// objc_getClass 查不到类——创建前先确保框架已加载（NativeLibrary.TryLoad 幂等）。</para>
    /// <para>失败诊断经 <paramref name="diag"/> 输出各步句柄（类/字符串/URL/alloc/init），
    /// 供区分「类缺失 / 字符串失败 / URL 失败 / init 拒绝」四类成因。</para>
    /// </remarks>
    /// <param name="path">本地文件路径或 http(s) URL。</param>
    /// <param name="diag">失败时的分步诊断（成功时为 null）。</param>
    /// <returns>AVURLAsset*（+1 自有）；任一步失败返回 <see cref="nint.Zero"/>。</returns>
    public static nint CreateUrlAsset(string path, out string? diag)
    {
        diag = null;
        // AVFoundation 惰性注册兜底：确保框架镜像已加载（Foundation 已由 AppleRuntime 静态构造预载）。
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsIOS())
        {
            NativeLibrary.TryLoad(
                "/System/Library/Frameworks/AVFoundation.framework/AVFoundation",
                typeof(AppleRuntime).Assembly, null, out _);
        }

        nint pool = AppleRuntime.objc_autoreleasePoolPush();
        try
        {
            Console.WriteLine($"[APPLE-DIAG] step=framework-loaded");
            nint nsUrlClass = AppleRuntime.Class("NSURL");
            Console.WriteLine($"[APPLE-DIAG] step=class-NSURL handle=0x{nsUrlClass:X}");
            nint nsAssetClass = AppleRuntime.Class("AVURLAsset");
            Console.WriteLine($"[APPLE-DIAG] step=class-AVURLAsset handle=0x{nsAssetClass:X}");
            nint nsPath = AppleRuntime.MakeNSString(path);
            Console.WriteLine($"[APPLE-DIAG] step=nsstring handle=0x{nsPath:X}");
            if (nsUrlClass == nint.Zero || nsAssetClass == nint.Zero || nsPath == nint.Zero)
            {
                diag = $"类/字符串解析失败: NSURL=0x{nsUrlClass:X} AVURLAsset=0x{nsAssetClass:X} NSString(path)=0x{nsPath:X}";
                return nint.Zero;
            }

            nint url;
            if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                // 网络流：URLWithString:
                url = AppleRuntime.objc_msgSend(nsUrlClass, AppleRuntime.Sel("URLWithString:"), nsPath);
            }
            else
            {
                // 本地文件：fileURLWithPath:
                url = AppleRuntime.objc_msgSend(nsUrlClass, AppleRuntime.Sel("fileURLWithPath:"), nsPath);
            }
            Console.WriteLine($"[APPLE-DIAG] step=nsurl handle=0x{url:X}");
            if (url == nint.Zero)
            {
                diag = $"NSURL 创建失败（fileURLWithPath/URLWithString 返回 nil）: path={path}";
                return nint.Zero;
            }

            nint asset = AppleRuntime.objc_msgSend(nsAssetClass, AppleRuntime.Sel("alloc"));
            Console.WriteLine($"[APPLE-DIAG] step=alloc handle=0x{asset:X}");
            if (asset == nint.Zero)
            {
                diag = "AVURLAsset alloc 返回 nil";
                return nint.Zero;
            }
            // initWithURL:options: —— options=nil（不强制精确时长，避免额外字典所有权负担）
            asset = AppleRuntime.objc_msgSend(asset, AppleRuntime.Sel("initWithURL:options:"), url, nint.Zero);
            Console.WriteLine($"[APPLE-DIAG] step=init handle=0x{asset:X}");
            if (asset == nint.Zero)
                diag = $"AVURLAsset initWithURL:options: 返回 nil（URL 被拒绝）: path={path}";
            return asset; // +1 自有（失败为 Zero）
        }
        finally
        {
            AppleRuntime.objc_autoreleasePoolPop(pool);
        }
    }

    /// <summary>取得资产时长（[asset duration]，CMTime 24 字节结构经末参指针取回）。</summary>
    /// <remarks>AVURLAsset 的 duration 为异步加载属性：同步访问可能返回 invalid（0/0）。
    /// 先经 loadValuesAsynchronouslyForKeys 同步等待加载（信号量阻塞，诊断/打开路径可接受），
    /// 或改用轨道 timeRange 兜底（轨道时长同步可得）。</remarks>
    public static AppleRuntime.CMTime GetAssetDuration(nint asset)
    {
        AppleRuntime.objc_msgSend_CMTime(asset, AppleRuntime.Sel("duration"), out var t);
        if (t.timescale != 0) return t;

        // duration 未加载：取首条轨道 timeRange.duration（同步属性，无需异步加载）
        nint tracks = AppleRuntime.objc_msgSend(asset, AppleRuntime.Sel("tracks"));
        if (tracks != nint.Zero)
        {
            nint count = AppleRuntime.objc_msgSend(tracks, AppleRuntime.Sel("count"));
            if (count != 0)
            {
                nint track = AppleRuntime.objc_msgSend(tracks, AppleRuntime.Sel("objectAtIndex:"), (nuint)0);
                if (track != nint.Zero)
                {
                    AppleRuntime.objc_msgSend_CMTimeRange(track, AppleRuntime.Sel("timeRange"), out var range);
                    if (range.Duration.timescale != 0) return range.Duration;
                }
            }
        }
        return t;
    }

    /// <summary>取得资产轨道数组（[asset tracks]，retained 供池外使用）。</summary>
    public static nint GetTracks(nint asset)
    {
        nint arr = AppleRuntime.objc_msgSend(asset, AppleRuntime.Sel("tracks"));
        return arr == nint.Zero ? nint.Zero : AppleRuntime.CFRetain(arr);
    }

    /// <summary>NSArray 元素个数。</summary>
    public static int GetArrayCount(nint nsArray)
        => nsArray == nint.Zero ? 0 : (int)AppleRuntime.objc_msgSend(nsArray, AppleRuntime.Sel("count"));

    /// <summary>NSArray 按索引取元素（autoreleased，须立即使用）。</summary>
    public static nint GetArrayObject(nint nsArray, int index)
        => AppleRuntime.objc_msgSend(nsArray, AppleRuntime.Sel("objectAtIndex:"), (nuint)index);

    /// <summary>AVAssetTrack 的 mediaType（"vide" / "soun" / "sbtl" …）。</summary>
    public static string? GetTrackMediaType(nint track)
    {
        nint mt = AppleRuntime.objc_msgSend(track, AppleRuntime.Sel("mediaType"));
        return AppleRuntime.GetString(mt);
    }

    /// <summary>轨道自然尺寸宽度（[track naturalSize].width）。</summary>
    public static int GetTrackWidth(nint track)
        => (int)AppleRuntime.objc_msgSend_CGSize(track, AppleRuntime.Sel("naturalSize")).width;

    /// <summary>轨道自然尺寸高度。</summary>
    public static int GetTrackHeight(nint track)
        => (int)AppleRuntime.objc_msgSend_CGSize(track, AppleRuntime.Sel("naturalSize")).height;

    /// <summary>创建 AVAssetReader（[[AVAssetReader alloc] initWithAsset:error:]），返回 +1 自有对象。</summary>
    public static nint CreateAssetReader(nint asset, out nint error)
    {
        error = nint.Zero;
        nint reader = AppleRuntime.objc_msgSend(AppleRuntime.Class("AVAssetReader"), AppleRuntime.Sel("alloc"));
        reader = AppleRuntime.objc_msgSend(reader, AppleRuntime.Sel("initWithAsset:error:"), asset, ref error);
        return reader;
    }

    /// <summary>向 AVAssetReader 添加输出（addOutput:）。</summary>
    public static void AssetReaderAddOutput(nint reader, nint output)
        => AppleRuntime.objc_msgSend(reader, AppleRuntime.Sel("addOutput:"), output);

    /// <summary>启动读取（startReading），返回是否成功（BOOL）。</summary>
    public static bool AssetReaderStartReading(nint reader)
        => (byte)AppleRuntime.objc_msgSend(reader, AppleRuntime.Sel("startReading")) != 0;

    /// <summary>读取器状态码（status）。</summary>
    public static int AssetReaderStatus(nint reader)
        => (int)AppleRuntime.objc_msgSend(reader, AppleRuntime.Sel("status"));

    /// <summary>取消读取（cancelReading）。</summary>
    public static void AssetReaderCancelReading(nint reader)
        => AppleRuntime.objc_msgSend(reader, AppleRuntime.Sel("cancelReading"));

    /// <summary>
    /// 创建 AVAssetReaderTrackOutput（[[alloc] initWithTrack:outputSettings:]）。
    /// <paramref name="outputSettings"/> 传 <see cref="nint.Zero"/> 表示 passthrough（不解码，产出压缩包）。
    /// 返回 +1 自有对象。
    /// </summary>
    public static nint CreateTrackOutput(nint track, nint outputSettings)
    {
        nint outp = AppleRuntime.objc_msgSend(AppleRuntime.Class("AVAssetReaderTrackOutput"), AppleRuntime.Sel("alloc"));
        outp = AppleRuntime.objc_msgSend(outp, AppleRuntime.Sel("initWithTrack:outputSettings:"), track, outputSettings);
        return outp;
    }

    /// <summary>从输出取下一个 CMSampleBuffer（copyNextSampleBuffer）。返回 +1 自有对象；流尾返回 <see cref="nint.Zero"/>。</summary>
    public static nint CopyNextSampleBuffer(nint output)
        => AppleRuntime.objc_msgSend(output, AppleRuntime.Sel("copyNextSampleBuffer"));

    /// <summary>
    /// 构建 CVPixelBuffer 属性字典（kCVPixelBufferPixelFormatTypeKey = pixelFormat；可选 IOSurfaceProperties 空字典；
    /// <paramref name="explicitSize"/> 为 true 时显式声明 Width/Height，供解码会话池按需分配）。
    /// 返回 +1 自有 NSDictionary；调用方用 <see cref="Release"/> 释放。
    /// </summary>
    /// <param name="pixelFormat">目标像素格式 FourCharCode（kCVPixelFormatType_*）。</param>
    /// <param name="iosurface">是否要求 IOSurface-backed 输出（零拷贝路径需要）。</param>
    /// <param name="width">显式宽度（像素；仅 <paramref name="explicitSize"/> 为 true 时写入）。</param>
    /// <param name="height">显式高度（像素；仅 <paramref name="explicitSize"/> 为 true 时写入）。</param>
    /// <param name="explicitSize">是否写入显式 Width/Height 键。</param>
    public static nint CreatePixelBufferAttributes(uint pixelFormat, bool iosurface,
        int width = 0, int height = 0, bool explicitSize = false)
    {
        nint pool = AppleRuntime.objc_autoreleasePoolPush();
        try
        {
            nint dict = AppleRuntime.objc_msgSend(AppleRuntime.Class("NSMutableDictionary"), AppleRuntime.Sel("alloc"));
            dict = AppleRuntime.objc_msgSend(dict, AppleRuntime.Sel("init"));

            nint keyFmt = AppleRuntime.MakeNSString("PixelFormatType");
            nint valFmt = AppleRuntime.objc_msgSend(
                AppleRuntime.Class("NSNumber"), AppleRuntime.Sel("numberWithUnsignedInt:"), pixelFormat);
            AppleRuntime.objc_msgSend(dict, AppleRuntime.Sel("setObject:forKey:"), valFmt, keyFmt);

            if (explicitSize && width > 0 && height > 0)
            {
                nint keyW = AppleRuntime.MakeNSString("Width");
                nint valW = AppleRuntime.objc_msgSend(
                    AppleRuntime.Class("NSNumber"), AppleRuntime.Sel("numberWithInt:"), (nuint)(uint)width);
                AppleRuntime.objc_msgSend(dict, AppleRuntime.Sel("setObject:forKey:"), valW, keyW);
                nint keyH = AppleRuntime.MakeNSString("Height");
                nint valH = AppleRuntime.objc_msgSend(
                    AppleRuntime.Class("NSNumber"), AppleRuntime.Sel("numberWithInt:"), (nuint)(uint)height);
                AppleRuntime.objc_msgSend(dict, AppleRuntime.Sel("setObject:forKey:"), valH, keyH);
            }

            if (iosurface)
            {
                nint keyIo = AppleRuntime.MakeNSString("IOSurfaceProperties");
                nint empty = AppleRuntime.objc_msgSend(AppleRuntime.Class("NSMutableDictionary"), AppleRuntime.Sel("alloc"));
                empty = AppleRuntime.objc_msgSend(empty, AppleRuntime.Sel("init"));
                AppleRuntime.objc_msgSend(dict, AppleRuntime.Sel("setObject:forKey:"), empty, keyIo);
                AppleRuntime.objc_release(empty); // 已被 dict 持有 +1，平衡 alloc/init
            }

            return dict; // +1 自有
        }
        finally
        {
            AppleRuntime.objc_autoreleasePoolPop(pool);
        }
    }

    /// <summary>
    /// 枚举系统音频编解码器组件（AudioComponentFindNext 'adec'/'aenc'），返回 FourCC 清单（诊断用）。
    /// VM 环境可能缺 AAC 解码组件——'fmt?' 失败时据此区分参数错与组件缺。
    /// </summary>
    /// <returns>形如 "adec:[aac ,alac,...] aenc:[...]" 的清单；查询失败返回错误说明。</returns>
    public static string ListAudioCodecs()
    {
        try
        {
            var sb = new System.Text.StringBuilder();
            foreach (string type in new[] { "adec", "aenc" })
            {
                sb.Append(type).Append(":[");
                var desc = new AppleRuntime.AudioComponentDescription
                {
                    componentType = FourCc(type),
                };
                nint comp = nint.Zero;
                int guard = 0;
                while (guard++ < 256)
                {
                    comp = AppleRuntime.AudioComponentFindNext(comp, in desc);
                    if (comp == nint.Zero) break;
                    if (AppleRuntime.AudioComponentGetDescription(comp, out var d) == 0)
                        sb.Append(FourCcString(d.componentSubType)).Append(',');
                }
                sb.Append("] ");
            }
            return sb.ToString();
        }
        catch (Exception ex)
        {
            return $"枚举失败: {ex.GetType().Name}";
        }
    }

    private static uint FourCc(string s)
        => ((uint)s[0] << 24) | ((uint)s[1] << 16) | ((uint)s[2] << 8) | s[3];

    private static string FourCcString(uint v)
    {
        Span<char> c = stackalloc char[4];
        c[0] = (char)(v >> 24); c[1] = (char)(v >> 16); c[2] = (char)(v >> 8); c[3] = (char)v;
        return new string(c);
    }

    /// <summary>extern CFString 常量取实际 CFStringRef（二级指针，须 <see cref="Marshal.ReadIntPtr(nint)"/> 解引用）。</summary>
    private static nint GetCoreMediaStringConstant(string symbol)
    {
        nint addr = AppleRuntime.GetGlobalSymbol("CoreMedia", symbol);
        return addr == nint.Zero ? nint.Zero : Marshal.ReadIntPtr(addr);
    }

    /// <summary>取得轨道的编解码器子类型 FourCharCode（如 'avc1' / 'hvc1' / 'aac '），用于映射 <c>VideoCodec</c> / <c>AudioCodec</c>。</summary>
    public static uint GetTrackCodecSubType(nint track)
    {
        nint fmtDesc = GetFirstTrackFormatDescription(track);
        if (fmtDesc == nint.Zero) return 0;
        uint sub = AppleRuntime.CMFormatDescriptionGetMediaSubType(fmtDesc);
        AppleRuntime.CFRelease(fmtDesc); // GetFirstTrackFormatDescription 返回 +1
        return sub;
    }

    /// <summary>取得轨道首个格式描述（[track formatDescriptions] 首元素），返回 +1（CFRetain）。</summary>
    public static nint GetFirstTrackFormatDescription(nint track)
    {
        nint pool = AppleRuntime.objc_autoreleasePoolPush();
        try
        {
            nint arr = AppleRuntime.objc_msgSend(track, AppleRuntime.Sel("formatDescriptions"));
            if (arr == nint.Zero) return nint.Zero;
            nint retainedArr = AppleRuntime.CFRetain(arr);
            try
            {
                nint count = AppleRuntime.CFArrayGetCount(retainedArr);
                if (count == nint.Zero) return nint.Zero;
                nint desc = AppleRuntime.CFArrayGetValueAtIndex(retainedArr, nint.Zero);
                return desc == nint.Zero ? nint.Zero : AppleRuntime.CFRetain(desc);
            }
            finally
            {
                AppleRuntime.CFRelease(retainedArr);
            }
        }
        finally
        {
            AppleRuntime.objc_autoreleasePoolPop(pool);
        }
    }

    /// <summary>
    /// 判定压缩样本是否非同步帧（非关键帧）。
    /// 路径：CMSampleBufferGetSampleAttachmentsArray(sbuf, 0) -> 首 CFDictionary ->
    /// 含 kCMSampleAttachmentKey_NotSync 即非关键帧（与 Mozilla / FFmpeg 判定一致）。
    /// 无附件数组时保守返回 <see langword="true"/>（视为非关键帧）。
    /// </summary>
    public static bool IsNotSyncSample(nint sampleBuffer)
    {
        nint attachments = AppleRuntime.CMSampleBufferGetSampleAttachmentsArray(sampleBuffer, 0);
        if (attachments == nint.Zero) return true;
        nint count = AppleRuntime.CFArrayGetCount(attachments);
        if (count == nint.Zero) return true;

        nint dict = AppleRuntime.CFArrayGetValueAtIndex(attachments, nint.Zero);
        if (dict == nint.Zero) return true;

        nint notSyncKey = GetCoreMediaStringConstant("kCMSampleAttachmentKey_NotSync");
        if (notSyncKey == nint.Zero) return true;

        return AppleRuntime.CFDictionaryContainsKey(dict, notSyncKey) != 0;
    }
}
