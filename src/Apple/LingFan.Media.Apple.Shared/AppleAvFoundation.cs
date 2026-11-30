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
public static unsafe class AppleAvFoundation
{
    /// <summary>NSString* → 托管字符串。</summary>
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
    /// 供区分「类缺失 / 字符串失败 / URL 失败 / init 拒绝」四类成因，不猜根因。</para>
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
    /// 提取音频轨道的 magic cookie（AAC=裸 AudioSpecificConfig）。
    /// AVAssetReader 场景实测：CMAudioFormatDescriptionGetMagicCookie 与扩展字典 esds 键均不可靠
    /// （返回封装态/取不到），唯一稳定路径是 formatDescriptions 首描述的 SampleDescriptionExtensionAtoms
    /// 字典中 'esds' CFData——经 CFDictionaryGetValue 直取（不经 CMFormatDescriptionGetExtension）。
    /// </summary>
    /// <param name="track">AVAssetTrack*（音频轨）。</param>
    /// <returns>cookie 字节（AAC 为裸 AudioSpecificConfig）；无则空数组。</returns>
    public static byte[] GetAudioMagicCookie(nint track)
    {
        nint fmtDesc = GetFirstTrackFormatDescription(track);
        if (fmtDesc == nint.Zero) return Array.Empty<byte>();
        try
        {
            // 路径A：官方 cookie 入口——AVAssetReader 场景返回完整 esds（首字节 0x03=ES_Descriptor tag，
            // 第十三跑 cookieHead=3 实证；无 FullBox 前缀）。封装态即解析取 ASC。
            nint ptr = AppleRuntime.CMAudioFormatDescriptionGetMagicCookie(fmtDesc, out nuint len);
            if (ptr != nint.Zero && len > 0)
            {
                var data = new byte[(int)len];
                Marshal.Copy(ptr, data, 0, (int)len);
                Console.WriteLine($"[APPLE-DIAG] cookie raw={len}bytes head={Convert.ToHexString(data.AsSpan(0, Math.Min(8, data.Length)))}");
                byte[] asc = TryParseCookieAsAsc(data);
                if (asc.Length > 0) return asc;
            }

            // 路径B：扩展字典直取 esds
            byte[] fromDict = TryEsdsFromExtensionDict(fmtDesc);
            if (fromDict.Length > 0) return fromDict;

            // 路径C：CMFormatDescriptionGetExtension
            return TryExtractAscFromEsds(fmtDesc);
        }
        finally
        {
            AppleRuntime.CFRelease(fmtDesc);
        }
    }

    /// <summary>把 cookie 字节按形态解析为裸 ASC：esds 封装（0x03 起或 FullBox+0x03）→ 解析；裸 ASC → 直用。</summary>
    private static byte[] TryParseCookieAsAsc(byte[] data)
    {
        if (data.Length == 0) return Array.Empty<byte>();
        if (data[0] == 0x03)
            return ParseEsDescriptor(data, 0);
        if (data.Length >= 5 && data[4] == 0x03)
            return ParseEsDescriptor(data, 4);
        uint ot = (uint)(data[0] >> 3);
        return ot is > 0 and < 31 && data.Length <= 8 ? data : Array.Empty<byte>();
    }

    /// <summary>经格式描述扩展属性字典直取 esds CFData 并解析 ASC（避开 CMFormatDescriptionGetExtension 的版本差异）。</summary>
    private static byte[] TryEsdsFromExtensionDict(nint fmtDesc)
    {
        // [fmtDesc extensions]？CMFormatDescription 无 objc extensions 属性——
        // 经 CMFormatDescriptionGetExtensions（C API，返回 CFDictionaryRef 借入）取全量扩展字典。
        nint dict = AppleRuntime.CMFormatDescriptionGetExtensions(fmtDesc);
        if (dict == nint.Zero) return Array.Empty<byte>();
        nint atomsKey = GetCoreMediaStringConstant("kCMFormatDescriptionExtension_SampleDescriptionExtensionAtoms");
        if (atomsKey == nint.Zero) return Array.Empty<byte>();
        nint atoms = AppleRuntime.CFDictionaryGetValue(dict, atomsKey);
        if (atoms == nint.Zero) return Array.Empty<byte>();
        nint esdsKey = AppleRuntime.MakeNSString("esds");
        nint cfData = AppleRuntime.CFDictionaryGetValue(atoms, esdsKey);
        if (cfData == nint.Zero) return Array.Empty<byte>();
        nint ptr = AppleRuntime.CFDataGetBytePtr(cfData);
        nint len = AppleRuntime.CFDataGetLength(cfData);
        if (ptr == nint.Zero || len <= 0) return Array.Empty<byte>();
        var esds = new byte[(int)len];
        Marshal.Copy(ptr, esds, 0, (int)len);
        return ParseEsdsForAsc(esds);
    }

    /// <summary>从格式描述扩展字典的 esds 原子解析 AAC DecoderSpecificInfo（裸 AudioSpecificConfig）。</summary>
    private static byte[] TryExtractAscFromEsds(nint fmtDesc)
    {
        nint atomKey = GetCoreMediaStringConstant("kCMFormatDescriptionExtension_SampleDescriptionExtensionAtoms");
        if (atomKey == nint.Zero) return Array.Empty<byte>();
        int status = AppleRuntime.CMFormatDescriptionGetExtension(fmtDesc, atomKey, out nint extDict);
        if (status != 0 || extDict == nint.Zero) return Array.Empty<byte>();

        nint cfKey = AppleRuntime.MakeNSString("esds");
        nint cfData = AppleRuntime.CFDictionaryGetValue(extDict, cfKey);
        if (cfData == nint.Zero) return Array.Empty<byte>();
        nint ptr = AppleRuntime.CFDataGetBytePtr(cfData);
        nint len = AppleRuntime.CFDataGetLength(cfData);
        if (ptr == nint.Zero || len <= 0) return Array.Empty<byte>();
        var esds = new byte[(int)len];
        Marshal.Copy(ptr, esds, 0, (int)len);
        return ParseEsdsForAsc(esds);
    }

    /// <summary>
    /// 解析 ES_Descriptor（ISO 14496-1）→ DecoderConfigDescriptor → DecoderSpecificInfo（tag 0x05）。
    /// esds 原子 = FullBox 头（version/flags 4 字节）+ ES_Descriptor；cookie 可能无 FullBox 前缀。
    /// </summary>
    private static byte[] ParseEsdsForAsc(byte[] esds)
    {
        int off = 4; // version/flags
        if (off >= esds.Length || esds[off] != 0x03) return Array.Empty<byte>();
        return ParseEsDescriptor(esds, off);
    }

    /// <summary>从 ES_Descriptor（tag 0x03）起点解析至 DecoderSpecificInfo。</summary>
    private static byte[] ParseEsDescriptor(byte[] esds, int off)
    {
        if (off >= esds.Length || esds[off] != 0x03) return Array.Empty<byte>();
        off++;
        int esLen = ReadDescLength(esds, ref off);
        if (esLen < 0) return Array.Empty<byte>();
        off += 3; // ES_ID(2) + flags(1)（本实现不处理依赖流标志，常见素材无）
        // 子 descriptor 序列：找 DecoderConfigDescriptor（tag 0x04）
        while (off < esds.Length)
        {
            byte tag = esds[off++];
            int len = ReadDescLength(esds, ref off);
            if (len < 0) return Array.Empty<byte>();
            int bodyStart = off;
            int bodyEnd = off + len;
            if (bodyEnd > esds.Length) return Array.Empty<byte>();
            if (tag == 0x04)
            {
                // DecoderConfigDescriptor：objectType(1)+streamType(1)+bufferSize(3)+maxBitrate(4)+avgBitrate(4) = 13 字节
                int p = bodyStart + 13;
                while (p < bodyEnd)
                {
                    byte subTag = esds[p++];
                    int subLen = ReadDescLength(esds, ref p);
                    if (subLen < 0 || p + subLen > bodyEnd) return Array.Empty<byte>();
                    if (subTag == 0x05)
                    {
                        var asc = new byte[subLen];
                        Array.Copy(esds, p, asc, 0, subLen);
                        return asc;
                    }
                    p += subLen;
                }
                return Array.Empty<byte>();
            }
            off = bodyEnd; // 其他 tag（SLConfig 等）按长度跳过
        }
        return Array.Empty<byte>();
    }

    /// <summary>
    /// 读 descriptor 的扩展长度编码（每字节低 7 位累积，0x80 续位，最多 4 字节），off 推进到 body 起点。
    /// 注意：长度值本身不参与定位（body 终点由下一 descriptor 的 tag 边界决定），仅消费长度字节。
    /// </summary>
    private static bool SkipDescLength(byte[] d, ref int off)
    {
        for (int i = 0; i < 4 && off < d.Length; i++)
        {
            byte b = d[off++];
            if ((b & 0x80) == 0) return true;
        }
        return false;
    }

    /// <summary>读 descriptor 扩展长度并返回长度值（off 推进到 body 起点）；失败返回 -1。</summary>
    private static int ReadDescLength(byte[] d, ref int off)
    {
        int len = 0;
        for (int i = 0; i < 4 && off < d.Length; i++)
        {
            byte b = d[off++];
            len = (len << 7) | (b & 0x7F);
            if ((b & 0x80) == 0) return len;
        }
        return -1;
    }

    /// <summary>
    /// 提取音频轨道的采样率/声道（经 CMAudioFormatDescriptionGetStreamBasicDescription）。
    /// </summary>
    /// <param name="track">AVAssetTrack*（音频轨）。</param>
    /// <param name="sampleRate">输出采样率（取不到为 0）。</param>
    /// <param name="channels">输出声道数（取不到为 0）。</param>
    public static void GetAudioStreamFormat(nint track, out int sampleRate, out int channels)
    {
        sampleRate = 0;
        channels = 0;
        nint fmtDesc = GetFirstTrackFormatDescription(track);
        if (fmtDesc == nint.Zero) return;
        try
        {
            nint asbdPtr = AppleRuntime.CMAudioFormatDescriptionGetStreamBasicDescription(fmtDesc);
            if (asbdPtr == nint.Zero) return;
            var asbd = Marshal.PtrToStructure<AppleRuntime.AudioStreamBasicDescription>(asbdPtr);
            sampleRate = (int)asbd.mSampleRate;
            channels = (int)asbd.mChannelsPerFrame;
        }
        finally
        {
            AppleRuntime.CFRelease(fmtDesc);
        }
    }

    /// <summary>
    /// 提取轨道的编解码器私有配置（标准 avcC / hvcC 字节），供解码器作为 <c>VideoSettings.CodecConfiguration</c> / <c>AudioSettings.CodecConfiguration</c>。
    /// 路径：CMFormatDescriptionGetExtension(desc, kCMFormatDescriptionExtension_SampleDescriptionExtensionAtoms)
    /// → CFDictionary → "avcC"（或 "hvcC"）CFData → 字节。
    /// </summary>
    public static byte[] GetTrackExtraData(nint track)
    {
        nint fmtDesc = GetFirstTrackFormatDescription(track);
        if (fmtDesc == nint.Zero) return Array.Empty<byte>();
        try
        {
            // 路径A（主）：CMVideoFormatDescriptionGetH264ParameterSetAtIndex / HEVC 同族——
            // 直接取参数集 NAL，按 avcC/hvcC 容器格式组装（解码器 AvcConfig.Parse 的输入口径）。
            byte[] fromApi = TryBuildCodecConfigFromParameterSets(fmtDesc);
            if (fromApi.Length > 0) return fromApi;

            // 路径B（兜底）：SampleDescriptionExtensionAtoms 字典里的现成 avcC/hvcC 原子。
            nint atomKey = GetCoreMediaStringConstant("kCMFormatDescriptionExtension_SampleDescriptionExtensionAtoms");
            if (atomKey == nint.Zero) return Array.Empty<byte>();

            int status = AppleRuntime.CMFormatDescriptionGetExtension(fmtDesc, atomKey, out nint extDict);
            if (status != 0 || extDict == nint.Zero) return Array.Empty<byte>();

            // 依次尝试 avcC / hvcC
            foreach (string key in new[] { "avcC", "hvcC" })
            {
                nint cfKey = AppleRuntime.MakeNSString(key);
                nint cfData = AppleRuntime.CFDictionaryGetValue(extDict, cfKey);
                if (cfData == nint.Zero) continue;

                nint ptr = AppleRuntime.CFDataGetBytePtr(cfData);
                nint len = AppleRuntime.CFDataGetLength(cfData);
                if (ptr == nint.Zero || len <= 0) continue;

                var data = new byte[(int)len];
                Marshal.Copy(ptr, data, 0, (int)len);
                return data;
            }
            return Array.Empty<byte>();
        }
        finally
        {
            AppleRuntime.CFRelease(fmtDesc);
        }
    }

    /// <summary>
    /// 经 CMVideoFormatDescription 参数集 API 组装 avcC（H.264）/ hvcC（HEVC）配置字节。
    /// 失败返回空数组（调用方走字典兜底）。
    /// </summary>
    private static byte[] TryBuildCodecConfigFromParameterSets(nint fmtDesc)
    {
        uint subType = AppleRuntime.CMFormatDescriptionGetMediaSubType(fmtDesc);
        bool hevc = subType == AppleRuntime.kCMVideoCodecType_HEVC;
        if (!hevc && subType != AppleRuntime.kCMVideoCodecType_H264)
            return Array.Empty<byte>();

        int st = hevc
            ? AppleRuntime.CMVideoFormatDescriptionGetHEVCParameterSetAtIndex(fmtDesc, 0, out _, out _, out nint countPtr, out int nalLen)
            : AppleRuntime.CMVideoFormatDescriptionGetH264ParameterSetAtIndex(fmtDesc, 0, out _, out _, out countPtr, out nalLen);
        int count = (int)countPtr;
        if (st != AppleRuntime.noErr || count <= 0)
            return Array.Empty<byte>();

        var sets = new List<byte[]>(count);
        for (nuint i = 0; i < (nuint)count; i++)
        {
            int ps = hevc
                ? AppleRuntime.CMVideoFormatDescriptionGetHEVCParameterSetAtIndex(fmtDesc, i, out nint ptr, out nuint len, out _, out _)
                : AppleRuntime.CMVideoFormatDescriptionGetH264ParameterSetAtIndex(fmtDesc, i, out ptr, out len, out _, out _);
            if (ps != AppleRuntime.noErr || ptr == nint.Zero || len == 0)
                return Array.Empty<byte>();
            var nal = new byte[(int)len];
            Marshal.Copy(ptr, nal, 0, (int)len);
            sets.Add(nal);
        }

        return hevc ? BuildHvcC(sets) : BuildAvcC(sets);
    }

    /// <summary>由 SPS/PPS NAL 组装 avcC（ISO 14496-15 AVCDecoderConfigurationRecord）。</summary>
    private static byte[] BuildAvcC(List<byte[]> sets)
    {
        // H264 参数集序：SPS 在前 PPS 在后（CoreMedia 文档口径）；按 NAL 头类型分拣更稳。
        var sps = new List<byte[]>();
        var pps = new List<byte[]>();
        foreach (var nal in sets)
        {
            if (nal.Length == 0) continue;
            int nalType = nal[0] & 0x1F;
            if (nalType == 7) sps.Add(nal);
            else if (nalType == 8) pps.Add(nal);
        }
        if (sps.Count == 0 || pps.Count == 0) return Array.Empty<byte>();

        byte[] s0 = sps[0];
        if (s0.Length < 4) return Array.Empty<byte>();
        using var ms = new MemoryStream();
        ms.WriteByte(1);            // configurationVersion
        ms.WriteByte(s0[1]);        // AVCProfileIndication
        ms.WriteByte(s0[2]);        // profile_compatibility
        ms.WriteByte(s0[3]);        // AVCLevelIndication
        ms.WriteByte(0xFF);         // 6 bits reserved + lengthSizeMinusOne=3（4 字节 NAL 长度）
        ms.WriteByte((byte)(0xE0 | sps.Count)); // 3 bits reserved + SPS 数
        foreach (var s in sps) { WriteUInt16BE(ms, s.Length); ms.Write(s); }
        ms.WriteByte((byte)pps.Count);
        foreach (var p in pps) { WriteUInt16BE(ms, p.Length); ms.Write(p); }
        return ms.ToArray();
    }

    /// <summary>由 VPS/SPS/PPS NAL 组装最小 hvcC（ISO 14496-15 HEVCDecoderConfigurationRecord，23 字节头 + arrays）。</summary>
    private static byte[] BuildHvcC(List<byte[]> sets)
    {
        var vps = new List<byte[]>();
        var sps = new List<byte[]>();
        var pps = new List<byte[]>();
        foreach (var nal in sets)
        {
            if (nal.Length < 2) continue;
            int nalType = (nal[0] >> 1) & 0x3F;
            if (nalType == 32) vps.Add(nal);
            else if (nalType == 33) sps.Add(nal);
            else if (nalType == 34) pps.Add(nal);
        }
        if (sps.Count == 0 || pps.Count == 0) return Array.Empty<byte>();

        using var ms = new MemoryStream();
        // 23 字节固定头：version=1 + 通用_profile_space/tier/profile_idc(1) + compatibility(4)
        // + constraint(6) + level(1) + minSpatialSegmentation(2) + parallelism(1) + chroma/bitDepth(3)
        // + avgFrameRate(2) + constantFrameRate/numTemporalLayers/temporalIdNested/lengthSizeMinusOne(1) + numOfArrays(1)
        byte[] header = new byte[23];
        header[0] = 1;
        header[13] = 0xF0; // min_spatial_segmentation_idc = 0（0xF000 保留位）
        header[15] = 0xFC; // parallelismType = 0（0xFC 保留位）
        header[16] = 0xFC | 1; // chromaFormatIdc = 1（4:2:0）
        header[17] = 0xF8 | 0; // bitDepthLumaMinus8 = 0
        header[18] = 0xF8 | 0; // bitDepthChromaMinus8 = 0
        header[21] = 0x0F;     // constantFrameRate=0 numTemporalLayers=1 temporalIdNested=0 lengthSizeMinusOne=3 → 0b00_001_0_11? 见下
        // 正确位布局：constantFrameRate(2b)=0 | numTemporalLayers(3b)=1 | temporalIdNested(1b)=1 | lengthSizeMinusOne(2b)=3
        header[21] = (0 << 6) | (1 << 3) | (1 << 2) | 3;
        int arrays = (vps.Count > 0 ? 1 : 0) + 1 + 1;
        header[22] = (byte)arrays;
        ms.Write(header);
        void WriteArray(int type, List<byte[]> nals)
        {
            ms.WriteByte((byte)(0x80 | type)); // array_completeness=1 + NAL 类型
            WriteUInt16BE(ms, nals.Count);
            foreach (var n in nals) { WriteUInt16BE(ms, n.Length); ms.Write(n); }
        }
        if (vps.Count > 0) WriteArray(32, vps);
        WriteArray(33, sps);
        WriteArray(34, pps);
        return ms.ToArray();
    }

    private static void WriteUInt16BE(Stream s, int v)
    {
        s.WriteByte((byte)(v >> 8));
        s.WriteByte((byte)(v & 0xFF));
    }

    /// <summary>
    /// 判定压缩样本是否非同步帧（非关键帧）。
    /// 路径：CMSampleBufferGetSampleAttachmentsArray(sbuf, 0) → 首 CFDictionary →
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
