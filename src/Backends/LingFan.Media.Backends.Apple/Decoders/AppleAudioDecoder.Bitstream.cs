namespace LingFan.Media.Backends.Apple.Decoders;

/// <summary>
/// 码流头解析分部：AAC AudioSpecificConfig 与 MP3 帧头的采样率/声道解析（纯位流解析，零原生调用）。
/// </summary>
internal sealed unsafe partial class AppleAudioDecoder
{
    // AAC AudioSpecificConfig（ISO/IEC 14496-3 第 1.6.2.1 节）解析
    private static readonly int[] AacSampleRates =
        { 96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350 };

    /// <summary>从 AudioSpecificConfig 首字节取 MPEG-4 AudioObjectType（高 5 位；空/异常回落 AAC-LC=2）。</summary>
    /// <param name="cookie">AudioSpecificConfig 字节。</param>
    /// <returns>AudioObjectType（输入 ASBD mFormatFlags 用）。</returns>
    internal static uint AacObjectTypeFromCookie(ReadOnlyMemory<byte> cookie)
    {
        if (cookie.Length == 0) return AppleRuntime.kMPEG4Object_AAC_LC;
        uint ot = (uint)(cookie.Span[0] >> 3);
        // AudioObjectType=31 为扩展标记（后续 6 位才是真实类型）；本实现仅支持基础类型，扩展回落 LC 并如实走 cookie 解码
        return ot is > 0 and < 31 ? ot : AppleRuntime.kMPEG4Object_AAC_LC;
    }

    /// <summary>
    /// 把裸 AudioSpecificConfig 包装成 AudioConverter 接受的 AAC magic cookie（ES_Descriptor，tag 0x03 起）。
    /// </summary>
    /// <remarks>
    /// AudioToolbox 的 <c>kAudioConverterDecompressionMagicCookie</c> 只接受完整 ES_Descriptor 形态；
    /// 直接传裸 ASC 会被拒绝（'fmt?'）。调用方已持有 esds 形态时原样透传，不重复包装。
    /// </remarks>
    /// <param name="cookie">裸 AudioSpecificConfig 或已封装 cookie。</param>
    /// <returns>ES_Descriptor 形态的 cookie 字节。</returns>
    internal static byte[] EnsureAacEsdsCookie(ReadOnlySpan<byte> cookie)
    {
        if (cookie.Length == 0) return Array.Empty<byte>();
        // 已封装：无 FullBox 前缀的 ES_Descriptor（0x03）原样可用。
        if (cookie[0] == 0x03) return cookie.ToArray();
        // 带 4 字节 FullBox 前缀的 esds：去掉前缀后取 ES_Descriptor。
        if (cookie.Length > 5 && cookie[0] == 0 && cookie[4] == 0x03) return cookie.Slice(4).ToArray();

        var dsi = new List<byte>(5 + cookie.Length);
        dsi.Add(0x05);
        AppendDescriptorLength(dsi, cookie.Length);
        dsi.AddRange(cookie);

        // DecoderConfigDescriptor body：objectType 0x40（MPEG-4 audio）、streamType 0x15（audio）、
        // bufferSizeDB 3 字节、maxBitrate/avgBitrate 各 4 字节，随后 DecoderSpecificInfo。
        var dcd = new List<byte>(13 + dsi.Count);
        dcd.Add(0x40);
        dcd.Add(0x15);
        dcd.AddRange(new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
        dcd.AddRange(dsi);

        var es = new List<byte>(4 + dcd.Count);
        es.Add(0x03);
        AppendDescriptorLength(es, 3 + 1 + 4 + dcd.Count);
        es.AddRange(new byte[] { 0x00, 0x01, 0x00 }); // ES_ID + flags
        es.Add(0x04);
        AppendDescriptorLength(es, dcd.Count);
        es.AddRange(dcd);
        return es.ToArray();
    }

    private static void AppendDescriptorLength(List<byte> dst, int length)
    {
        dst.Add((byte)(0x80 | ((length >> 21) & 0x7F)));
        dst.Add((byte)(0x80 | ((length >> 14) & 0x7F)));
        dst.Add((byte)(0x80 | ((length >> 7) & 0x7F)));
        dst.Add((byte)(length & 0x7F));
    }

    private static bool TryParseAacAudioSpecificConfig(ReadOnlyMemory<byte> asc, out int sampleRate, out int channels)
    {
        sampleRate = 0;
        channels = 0;
        var s = asc.Span;
        if (s.Length < 2) return false;

        int b0 = s[0];
        int b1 = s[1];
        int srIndex = ((b0 & 0x07) << 1) | (b1 >> 7);
        int chConfig = (b1 >> 3) & 0x0F;
        if (srIndex >= AacSampleRates.Length) return false;

        sampleRate = AacSampleRates[srIndex];
        channels = chConfig switch
        {
            1 => 1,
            2 => 2,
            3 => 3,
            4 => 4,
            5 => 5,
            6 => 6,
            7 => 8,
            11 => 7,
            _ => 0,
        };
        return sampleRate > 0 && channels > 0;
    }

    // MP3 帧头（MPEG1 Layer III 为主）解析，用于懒回填 Output*
    private static bool TryParseMp3FrameHeader(ReadOnlyMemory<byte> data, out int sampleRate, out int channels)
    {
        sampleRate = 0;
        channels = 0;
        var s = data.Span;
        if (s.Length < 4) return false;
        if (s[0] != 0xFF || (s[1] & 0xE0) != 0xE0) return false;

        int version = (s[1] >> 3) & 0x03;   // 11=MPEG1, 10=MPEG2, 00=MPEG2.5
        int srIndex = (s[2] >> 2) & 0x03;
        int chMode = (s[3] >> 6) & 0x03;      // 11=单声道

        int ver = version switch
        {
            3 => 1,   // MPEG1
            2 => 2,   // MPEG2
            _ => 25,  // MPEG2.5
        };
        int[] sr1 = { 44100, 48000, 32000, 0 };
        int[] sr2 = { 22050, 24000, 16000, 0 };
        sampleRate = ver == 1 ? sr1[srIndex] : sr2[srIndex];
        channels = chMode == 3 ? 1 : 2;
        return sampleRate > 0;
    }
}