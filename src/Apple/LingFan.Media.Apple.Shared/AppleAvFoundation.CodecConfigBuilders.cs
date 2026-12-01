using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace LingFan.Media.Apple.Shared;

// AppleAvFoundation 的参数集构建段（TryBuildCodecConfigFromParameterSets/BuildAvcC/BuildHvcC/WriteUInt16BE/WriteUInt32BE），部分类，由 AppleAvFoundation.CodecConfig.cs 按职责拆分，编译期等价。
public static unsafe partial class AppleAvFoundation
{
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
