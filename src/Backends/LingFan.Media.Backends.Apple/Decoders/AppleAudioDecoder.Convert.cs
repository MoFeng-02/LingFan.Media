using System.Runtime.CompilerServices;
using LingFan.Media.Apple.Shared;

namespace LingFan.Media.Backends.Apple.Decoders;

/// <summary>
/// 转换通路分部：AudioConverterFillComplexBuffer 拉模式解码（输入回调、单包解码与转换器排空）。
/// </summary>
internal sealed unsafe partial class AppleAudioDecoder
{
    // 输出缓冲（固定容量，单包解出的 PCM 远小于此；HE-AAC 多声道亦覆盖）
    private byte[] _outBuffer = Array.Empty<byte>();
    private int _outCapacity;
    private AppleRuntime.AudioBufferList _outList;

    /// <summary>Float32 交错样本 -> S16 交错字节（钳位 [-1,1]，小端）。dst 长度 = src 长度 / 2。</summary>
    private static void ConvertF32ToS16(ReadOnlySpan<byte> src, Span<byte> dst)
    {
        var floats = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(src);
        for (int i = 0; i < floats.Length; i++)
        {
            float f = floats[i];
            int v = f >= 1f ? 32767 : f <= -1f ? -32768 : (int)(f * 32767f);
            dst[i * 2] = (byte)(v & 0xFF);
            dst[i * 2 + 1] = (byte)((v >> 8) & 0xFF);
        }
    }

    // 输入回调（AudioConverterComplexInputDataProc）相关状态
    private GCHandle _gcHandle;          // refCon -> this
    private nint _inputProcPtr;          // 静态回调的函数指针
    private bool _inputHasData;          // 当前包是否仍有未供应的压缩数据
    private nint _inputPtr;              // 当前包数据指针（fixed 块内有效）
    private int _inputLength;
    private AppleRuntime.AudioStreamPacketDescription _pd; // 单包描述（fixed 块内被引用）
    private nint _pdPtr;
    private long _drainAnchorTicks;      // 最近输入包的末端时间（排空尾帧的 PTS 锚点）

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
    }

    private void DecodeOne(MediaPacket pkt)
    {
        byte[] data = pkt.Data.ToArray();
        int total = data.Length;
        if (total == 0) return;

        // MP3 等未知采样率：首包懒解析 MPEG 帧头回填 Output*（转换器输出率按输入推导，无需重建）
        if (_codecType == AudioCodec.MP3 && _outputSampleRate == 0
            && TryParseMp3FrameHeader(data, out int sr, out int ch))
        {
            _outputSampleRate = sr;
            _outputChannels = ch;
            _bytesPerOutputPacket = 4 * _outputChannels; // F32
        }

        _inputLength = total;
        _inputHasData = true;
        _pd.mStartOffset = 0;
        _pd.mDataByteSize = (uint)total;
        _pd.mVariableFramesInPacket = (uint)_framesPerPacket;

        byte[] pcm = Array.Empty<byte>();
        int totalFrames = 0;

        nint refCon = GCHandle.ToIntPtr(_gcHandle);
        fixed (byte* pIn = data)
        fixed (AppleRuntime.AudioStreamPacketDescription* pPd = &_pd)
        fixed (byte* pOut = _outBuffer)
        fixed (AppleRuntime.AudioBufferList* pList = &_outList)
        {
            _inputPtr = (nint)pIn;
            _pdPtr = (nint)pPd;
            totalFrames = PumpConverted(pOut, pList, refCon, ref pcm, totalFrames);
        }
        _inputHasData = false;

        // 记录本包末端时间：转换器可能把部分 PCM 留到后续拉取/排空，尾帧以此为锚
        long endTicks = pkt.Timestamp.Ticks + pkt.Duration.Ticks;
        if (endTicks > _drainAnchorTicks) _drainAnchorTicks = endTicks;

        EnqueueDecoded(pcm, totalFrames, pkt.Timestamp);
    }

    /// <summary>
    /// 连续从转换器取出本次输入可产出的全部 PCM（F32 交错），转为 S16 追加到 <paramref name="pcm"/>。
    /// </summary>
    /// <param name="pOut">转换器输出缓冲（F32 交错）。</param>
    /// <param name="pList">输出 AudioBufferList（调用方 fixed 块内有效）。</param>
    /// <param name="refCon">输入回调上下文（解码器 this 的 GCHandle）。</param>
    /// <param name="pcm">S16 累积缓冲；容量不足时按需扩容。</param>
    /// <param name="totalFrames">已累积的输出帧数（每帧含全部声道）。</param>
    /// <returns>累计的输出帧数。</returns>
    private int PumpConverted(byte* pOut, AppleRuntime.AudioBufferList* pList, nint refCon,
        ref byte[] pcm, int totalFrames)
    {
        while (true)
        {
            pList->mNumberBuffers = 1;
            pList->mBuffers.mNumberChannels = (uint)_outputChannels;
            pList->mBuffers.mData = (nint)pOut;
            pList->mBuffers.mDataByteSize = (uint)_outCapacity;

            // ioOutputDataPacketSize 是本次期望的输出包数上限；输出 ASBD 的 mFramesPerPacket=1。
            // 上限取单包解码帧数：请求大于单个输入包可解出的帧数时，转换器在首个包之后会返回 0 个输出包。
            int outPackets = Math.Min(_outCapacity / _bytesPerOutputPacket, _framesPerPacket);
            int fillSt = AppleRuntime.AudioConverterFillComplexBuffer(
                _converter, _inputProcPtr, refCon, ref outPackets, (nint)pList, nint.Zero);
            if (fillSt != AppleRuntime.noErr || outPackets <= 0) break;

            int frameBytes = _outputChannels * 2;                   // 每帧 S16 字节数（交错全声道）
            int producedBytes = outPackets * _bytesPerOutputPacket; // F32 字节数
            int needed = (totalFrames + outPackets) * frameBytes;
            if (pcm.Length < needed)
                Array.Resize(ref pcm, Math.Max(needed, pcm.Length * 2));

            ConvertF32ToS16(new ReadOnlySpan<byte>(pOut, producedBytes),
                pcm.AsSpan(totalFrames * frameBytes, outPackets * frameBytes));
            totalFrames += outPackets;
            // 本次调用已取得压缩包（_inputHasData 由 InputProc 置 false）：本包可解出的帧已随本次输出返回，
            // 不再追加一次会得到 0 个输出包的拉取，否则转换器后续输入不再产出。
            if (!_inputHasData) break;
        }
        return totalFrames;
    }

    /// <summary>把一次解码（或排空）产出的 PCM 封装为单个音频帧入队；无产出时不入队。</summary>
    /// <param name="pcm">S16 交错 PCM 缓冲。</param>
    /// <param name="totalFrames">有效输出帧数（每帧含全部声道）。</param>
    /// <param name="timestamp">该批 PCM 的呈现时间戳。</param>
    private void EnqueueDecoded(byte[] pcm, int totalFrames, TimeSpan timestamp)
    {
        if (totalFrames <= 0 || _outputChannels <= 0 || _outputSampleRate <= 0) return;
        int byteLength = totalFrames * _outputChannels * 2;
        if (byteLength > pcm.Length) return;
        TimeSpan duration = TimeSpan.FromSeconds((double)totalFrames / _outputSampleRate);
        _pendingFrames.Enqueue(new AudioFrame(
            pcm.AsMemory(0, byteLength), _outputSampleRate, _outputChannels, SampleFormat.S16,
            timestamp, duration, totalFrames));
    }

    private void DrainConverter()
    {
        if (_converter == nint.Zero) return;
        _inputHasData = false;

        byte[] pcm = Array.Empty<byte>();
        int totalFrames = 0;
        nint refCon = GCHandle.ToIntPtr(_gcHandle);
        fixed (byte* pOut = _outBuffer)
        fixed (AppleRuntime.AudioBufferList* pList = &_outList)
        {
            totalFrames = PumpConverted(pOut, pList, refCon, ref pcm, totalFrames);
        }
        // 排空帧是最近输入包遗留的尾段 PCM：以该包末端时间为锚（无输入历史时退回 Zero）
        var anchor = _drainAnchorTicks > 0 ? TimeSpan.FromTicks(_drainAnchorTicks) : TimeSpan.Zero;
        EnqueueDecoded(pcm, totalFrames, anchor);
    }

    /// <remarks>UnmanagedCallersOnly 回调内任何托管异常穿透原生边界即 SIGABRT——全体 try/catch 兜底。</remarks>
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int InputProc(nint converter, uint* ioNumberDataPackets, nint ioData,
        nint* outDataPacketDescription, nint userData)
    {
        try
        {
            return InputProcCore(ioNumberDataPackets, ioData, outDataPacketDescription, userData);
        }
        catch (Exception)
        {
            // 此处必须吞掉异常并按无数据应答，否则托管异常穿透 UnmanagedCallersOnly 回调边界导致进程中止。
            *ioNumberDataPackets = 0;
            return AppleRuntime.noErr;
        }
    }

    private static unsafe int InputProcCore(uint* ioNumberDataPackets, nint ioData,
        nint* outDataPacketDescription, nint userData)
    {
        var dec = GCHandle.FromIntPtr(userData).Target as AppleAudioDecoder;
        if (dec is null) return AppleRuntime.noErr;

        // 无更多压缩数据：告知转换器停止拉取（其将输出已缓冲 PCM 或返回）
        if (!dec._inputHasData)
        {
            *ioNumberDataPackets = 0;
            return AppleRuntime.noErr;
        }

        var abl = (AppleRuntime.AudioBufferList*)ioData;
        abl->mNumberBuffers = 1;
        abl->mBuffers.mNumberChannels = (uint)dec._outputChannels;
        abl->mBuffers.mData = dec._inputPtr;
        abl->mBuffers.mDataByteSize = (uint)dec._inputLength;

        *ioNumberDataPackets = 1;
        *outDataPacketDescription = dec._pdPtr;
        dec._inputHasData = false; // 当前包已交付，下次拉取返回 0
        return AppleRuntime.noErr;
    }
}
