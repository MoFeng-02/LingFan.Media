namespace Mp4DemuxProbe;

/// <summary>
/// 最小合法 MP4 合成：单视频轨（avc1 + avcC），可配置采样数/chunk 布局/ctts/stss/co64/elst，
/// 供解析与读取判据构造期望真值已知的文件。
/// </summary>
/// <remarks>
/// 布局约定（用例据此独立推导期望值）：timescale=1000，每采样 delta=100（10fps），
/// 采样字节内容 = 重复的 (byte)(采样序号+1)，大小 = 4+采样序号（变长 stsz）；
/// chunk 划分由 samplesPerChunk 给出；mdat 紧随 moov。
/// </remarks>
internal static class MinimalMp4
{
    /// <summary>合成参数。</summary>
    /// <param name="SampleCount">采样总数。</param>
    /// <param name="SamplesPerChunk">每 chunk 采样数（整除或不整除均可，末 chunk 取余）。</param>
    /// <param name="WithCtts">是否带 ctts（v1，偏移模式 +50/-50 交替，验负偏移）。</param>
    /// <param name="WithStss">是否带 stss（每 3 个采样一个关键帧：1,4,7...）。</param>
    /// <param name="UseCo64">chunk 偏移用 co64（否则 stco）。</param>
    /// <param name="EditMediaTime">elst media_time（null=无 elst；-1=空编辑）。</param>
    internal sealed record Options(
        int SampleCount = 6, int SamplesPerChunk = 3, bool WithCtts = true,
        bool WithStss = true, bool UseCo64 = false, long? EditMediaTime = null);

    /// <summary>采样字节内容（期望真值：用例与读取判据共用同一独立定义）。</summary>
    /// <param name="sampleIndex">0 起采样序号。</param>
    public static byte[] SampleBytes(int sampleIndex)
    {
        var data = new byte[4 + sampleIndex];
        Array.Fill(data, (byte)(sampleIndex + 1));
        return data;
    }

    /// <summary>合成完整文件字节。</summary>
    /// <param name="opt">合成参数。</param>
    public static byte[] Build(Options opt)
    {
        int chunkCount = (opt.SampleCount + opt.SamplesPerChunk - 1) / opt.SamplesPerChunk;
        // 先合成 moov（占位偏移），量出 moov 实际长度后回填真实 chunk 偏移再合成一次——
        // co64/stco 定宽，两次合成的 moov 长度一致，偏移收敛。
        // mdat 载荷起点 = ftyp box(24：头 8 + major 4 + minor 4 + 兼容 8) + moov box 头(8) + moov 载荷长 + mdat 头(8)
        byte[] moov = BuildMoov(opt, chunkCount, mdatPayloadOffset: 0);
        long mdatPayload = 24 + 8 + moov.Length + 8;
        moov = BuildMoov(opt, chunkCount, mdatPayload);

        var f = new Mp4Builder();
        f.Box("ftyp", b => b.FourCC("isom").U32(0x200).FourCC("isom").FourCC("mp42"));
        f.Box("moov", b => b.Raw(moov));
        f.Box("mdat", b =>
        {
            for (int i = 0; i < opt.SampleCount; i++) b.Raw(SampleBytes(i));
        });
        return f.ToArray();
    }

    private static byte[] BuildMoov(Options opt, int chunkCount, long mdatPayloadOffset)
    {
        var m = new Mp4Builder();
        m.Box("mvhd", b => b.FullBox(0).Zeros(8).U32(1000).U32((uint)(opt.SampleCount * 100)).Zeros(80));
        m.Box("trak", b =>
        {
            b.Box("tkhd", t => t.FullBox(0).Zeros(8).U32(1).Zeros(4).U32((uint)(opt.SampleCount * 100))
                .Zeros(8).U16(0).U16(0).U16(0).U16(0)
                .U32(0x00010000).U32(0).U32(0)
                .U32(0).U32(0x00010000).U32(0)
                .U32(0).U32(0).U32(0x40000000)
                .U32(320u << 16).U32(240u << 16));
            if (opt.EditMediaTime is long mt)
                b.Box("edts", e => e.Box("elst", l => l.FullBox(0)
                    .U32(1).U32((uint)(opt.SampleCount * 100)).U32(unchecked((uint)mt)).U32(0x00010000)));
            b.Box("mdia", d =>
            {
                d.Box("mdhd", h => h.FullBox(0).Zeros(8).U32(1000).U32((uint)(opt.SampleCount * 100)).U16(0x55C4).U16(0));
                d.Box("hdlr", h => h.FullBox(0).U32(0).FourCC("vide").Zeros(12).U8(0));
                d.Box("minf", f => f.Box("stbl", s =>
                {
                    s.Box("stsd", x => x.FullBox(0).U32(1).Box("avc1", v =>
                    {
                        v.Zeros(6).U16(1);
                        v.Zeros(2 + 2 + 12);
                        v.U16(320).U16(240);
                        v.U32(0x00480000).U32(0x00480000);
                        v.U32(0).U16(1).Zeros(32).U16(0x18).U16(0xFFFF);
                        v.Box("avcC", c => c.Raw(new byte[] { 1, 0x42, 0xC0, 0x1E, 0xFF, 0xE1, 0, 2, 0x67, 0x42, 1, 0, 1, 0x68, 0xCE }));
                    }));
                    s.Box("stts", x => { x.FullBox(0).U32(1).U32((uint)opt.SampleCount).U32(100); });
                    if (opt.WithCtts)
                        s.Box("ctts", x =>
                        {
                            x.FullBox(1).U32((uint)opt.SampleCount);
                            for (int i = 0; i < opt.SampleCount; i++)
                                x.U32(1).U32(unchecked((uint)(i % 2 == 0 ? 50 : -50)));
                        });
                    s.Box("stsc", x =>
                    {
                        // 末 chunk 采样数不同则拆两条 run
                        int lastChunkSamples = opt.SampleCount - (chunkCount - 1) * opt.SamplesPerChunk;
                        int runs = lastChunkSamples == opt.SamplesPerChunk ? 1 : 2;
                        x.FullBox(0).U32((uint)runs).U32(1).U32((uint)opt.SamplesPerChunk).U32(1);
                        if (runs == 2) x.U32((uint)chunkCount).U32((uint)lastChunkSamples).U32(1);
                    });
                    s.Box("stsz", x =>
                    {
                        x.FullBox(0).U32(0).U32((uint)opt.SampleCount);
                        for (int i = 0; i < opt.SampleCount; i++) x.U32((uint)(4 + i));
                    });
                    // chunk 偏移：mdat 载荷起点 + 前序 chunk 字节和
                    var offsets = new List<long>();
                    long off = mdatPayloadOffset;
                    for (int c = 0; c < chunkCount; c++)
                    {
                        offsets.Add(off);
                        int first = c * opt.SamplesPerChunk;
                        int n = Math.Min(opt.SamplesPerChunk, opt.SampleCount - first);
                        for (int i = first; i < first + n; i++) off += 4 + i;
                    }
                    if (opt.UseCo64)
                        s.Box("co64", x => { x.FullBox(0).U32((uint)chunkCount); foreach (long o in offsets) x.U64((ulong)o); });
                    else
                        s.Box("stco", x => { x.FullBox(0).U32((uint)chunkCount); foreach (long o in offsets) x.U32((uint)o); });
                    if (opt.WithStss)
                        s.Box("stss", x =>
                        {
                            var syncs = new List<int>();
                            for (int i = 0; i < opt.SampleCount; i += 3) syncs.Add(i + 1);
                            x.FullBox(0).U32((uint)syncs.Count);
                            foreach (int n in syncs) x.U32((uint)n);
                        });
                }));
            });
        });
        return m.ToArray();
    }
}