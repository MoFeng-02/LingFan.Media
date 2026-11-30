using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace LingFan.Media.Apple.Shared;

// AppleAvFoundation 的编解码器配置提取职责段（部分类）：音频 magic cookie（ASC/esds 解析）
// 与视频 avcC/hvcC 配置组装（参数集 API 主路径 + 扩展字典兜底）。
public static unsafe partial class AppleAvFoundation
{
        /// <summary>
    /// 提取音频轨道的 magic cookie（AAC=裸 AudioSpecificConfig）。
    /// AVAssetReader 路径下 CMAudioFormatDescriptionGetMagicCookie 与扩展字典 esds 键均不可靠
    /// （返回封装态/取不到），稳定路径是 formatDescriptions 首描述的 SampleDescriptionExtensionAtoms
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
            // 路径A：官方 cookie 入口——AVAssetReader 路径返回完整 esds（首字节 0x03=ES_Descriptor tag，
            // 无 FullBox 前缀）。封装态即解析取 ASC。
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

    /// <summary>把 cookie 字节按形态解析为裸 ASC：esds 封装（0x03 起或 FullBox+0x03）-> 解析；裸 ASC -> 直用。</summary>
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
    /// 解析 ES_Descriptor（ISO 14496-1）-> DecoderConfigDescriptor -> DecoderSpecificInfo（tag 0x05）。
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
    /// -> CFDictionary -> "avcC"（或 "hvcC"）CFData -> 字节。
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
        header[21] = 0x0F;     // constantFrameRate=0 numTemporalLayers=1 temporalIdNested=0 lengthSizeMinusOne=3 即 0b00_001_0_11? 见下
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
}
