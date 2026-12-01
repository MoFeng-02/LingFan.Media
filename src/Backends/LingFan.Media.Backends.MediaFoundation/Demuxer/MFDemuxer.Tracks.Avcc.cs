using System.Runtime.Versioning;
using LingFan.Media.Backends.MediaFoundation.Concurrency;
using LingFan.Media.Backends.MediaFoundation.Interop;

namespace LingFan.Media.Backends.MediaFoundation.Demuxer;

// MFDemuxer 的属性与 AVCC 解析段（TryGetBlob/ParseAvcCToAnnexB/AppendLengthPrefixedNal/IndexOfFourCC/MapAudioCodec/MapVideoCodec），部分类，由 MFDemuxer.Tracks.cs 按职责拆分，编译期等价。
internal sealed partial class MFDemuxer
{
    /// <summary>读取 IMFAttributes Blob 属性（GetAllocatedBlob=slot13，AOT 安全：原生自分配 buffer 并返回指针+长度，
    /// 与已工作的 GetBlobSize 同形，彻底绕开 GetBlob「原生向调用方 buffer 大块写入」在 AOT 发布二进制静默 AV 退出的路径）。
    /// 属性不存在返回空数组。</summary>
    private static byte[] TryGetBlob(IntPtr attributesPtr, Guid key)
    {
        // Guid 用 GCHandle 固定后传 IntPtr 地址（与 GetBlobSize/GetAllocatedBlob 的 IntPtr guidKey 一致）。
        var kh = GCHandle.Alloc(key, GCHandleType.Pinned);
        IntPtr keyPtr = kh.AddrOfPinnedObject();
        IntPtr blobPtr = IntPtr.Zero;
        uint size = 0;
        try
        {
            var getAllocatedBlob = MfVTable.Get<IMFAttributes_GetAllocatedBlob>(attributesPtr, 13);
            try
            {
                if (getAllocatedBlob(attributesPtr, keyPtr, out blobPtr, out size) < 0 || size == 0 || blobPtr == IntPtr.Zero)
                {
                    return Array.Empty<byte>();
                }
                var result = new byte[size];
                Marshal.Copy(blobPtr, result, 0, (int)size);
                return result;
            }
            catch (Exception)
            {
                // 原生属性读取异常（极少见）不应中断 Open；缺失序列头的解码失败会在后续 ProcessOutput 暴露
                return Array.Empty<byte>();
            }
            finally
            {
                // GetAllocatedBlob 用 CoTaskMem 分配，须 FreeCoTaskMem（非 FreeHGlobal）。
                if (blobPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(blobPtr);
            }
        }
        finally
        {
            kh.Free();
        }
    }

    /// <summary>
    /// 从 stsd 盒数据（MF_MT_MPEG4_SAMPLE_DESCRIPTION 透传）中定位 avcC / hvcC 盒，
    /// 把参数集（SPS/PPS/VPS）转换为 Annex-B 序列头（00 00 00 01 起始码拼接）。
    /// 解析失败返回空数组（解码器侧兜底：无序列头时不设置 MF_MT_MPEG_SEQUENCE_HEADER）。
    /// </summary>
    private static byte[] ParseAvcCToAnnexB(byte[] stsd)
    {
        // avcC 盒（ISO/IEC 14496-15 5.3.3.1）：configurationVersion(1) profile(1) compat(1) level(1)
        //   lengthSizeMinusOne(1, 低2位) numOfSPS(1, 低5位) { spsLen(2BE) sps } numOfPPS(1) { ppsLen(2BE) pps }
        int avcc = IndexOfFourCC(stsd, (byte)'a', (byte)'v', (byte)'c', (byte)'C');
        if (avcc >= 0)
        {
            var output = new List<byte>(64);
            int p = avcc + 4; // 跳过 fourcc，指向 configurationVersion
            if (p + 6 > stsd.Length) return Array.Empty<byte>();
            int numSps = stsd[p + 5] & 0x1F;
            p += 6;
            for (int i = 0; i < numSps; i++)
                if (!AppendLengthPrefixedNal(stsd, ref p, output)) return Array.Empty<byte>();
            if (p >= stsd.Length) return Array.Empty<byte>();
            int numPps = stsd[p];
            p += 1;
            for (int i = 0; i < numPps; i++)
                if (!AppendLengthPrefixedNal(stsd, ref p, output)) return Array.Empty<byte>();
            return output.ToArray();
        }

        // hvcC 盒（ISO/IEC 14496-15 8.3.3.1）：22 字节固定头 + numOfArrays(1) +
        //   每数组 { arrayHeader(1) numNalus(2BE) { naluLen(2BE) nalu } }（含 VPS/SPS/PPS 数组）
        int hvcc = IndexOfFourCC(stsd, (byte)'h', (byte)'v', (byte)'c', (byte)'C');
        if (hvcc >= 0)
        {
            var output = new List<byte>(128);
            int p = hvcc + 4 + 22;
            if (p >= stsd.Length) return Array.Empty<byte>();
            int numArrays = stsd[p];
            p += 1;
            for (int a = 0; a < numArrays; a++)
            {
                if (p + 3 > stsd.Length) return Array.Empty<byte>();
                int numNalus = (stsd[p + 1] << 8) | stsd[p + 2];
                p += 3;
                for (int n = 0; n < numNalus; n++)
                    if (!AppendLengthPrefixedNal(stsd, ref p, output)) return Array.Empty<byte>();
            }
            return output.ToArray();
        }

        return Array.Empty<byte>();
    }

    /// <summary>读取「2 字节大端长度 + NAL 数据」并以 00 00 00 01 起始码追加到 output。越界返回 false。</summary>
    private static bool AppendLengthPrefixedNal(byte[] data, ref int p, List<byte> output)
    {
        if (p + 2 > data.Length) return false;
        int len = (data[p] << 8) | data[p + 1];
        p += 2;
        if (len <= 0 || p + len > data.Length) return false;
        output.Add(0); output.Add(0); output.Add(0); output.Add(1);
        for (int i = 0; i < len; i++) output.Add(data[p + i]);
        p += len;
        return true;
    }

    /// <summary>在字节数组中查找 4 字节 fourcc，返回起始索引；未找到返回 -1。</summary>
    private static int IndexOfFourCC(byte[] data, byte c0, byte c1, byte c2, byte c3)
    {
        for (int i = 0; i + 4 <= data.Length; i++)
            if (data[i] == c0 && data[i + 1] == c1 && data[i + 2] == c2 && data[i + 3] == c3)
                return i;
        return -1;
    }

    private static AudioCodec MapAudioCodec(Guid subtype) => subtype switch
    {
        _ when subtype == MFConstants.MFAudioFormat_AAC => AudioCodec.AAC,
        _ when subtype == MFConstants.MFAudioFormat_MP3 => AudioCodec.MP3,
        _ when subtype == MFConstants.MFAudioFormat_PCM => AudioCodec.PCM,
        _ => AudioCodec.Unknown
    };

    private static VideoCodec MapVideoCodec(Guid subtype) => subtype switch
    {
        _ when subtype == MFConstants.MFVideoFormat_H264 => VideoCodec.H264,
        _ when subtype == MFConstants.MFVideoFormat_H265 => VideoCodec.H265,
        _ when subtype == MFConstants.MFVideoFormat_HEVC => VideoCodec.H265,
        _ when subtype == MFConstants.MFVideoFormat_HEVC_ES => VideoCodec.H265,
        _ => VideoCodec.Unknown
    };
}
