using System.Buffers;
using System.Runtime.CompilerServices;

using LingFan.Media.Outputs.Shared.Pcm;

namespace LingFan.Media.Outputs.OHAudio;

// 数据通路分部：Submit 背压写入、渲染回调拉取与 S16 软件增益。
// 环形缓冲由 _gate 保护（管线线程写入 / 音频回调线程拉取）。
internal sealed unsafe partial class OHAudioOutput
{
    private byte[] _ring = [];
    private int _readPos;
    private int _writePos;
    private int _count;
    private long _callbackCount;
    private long _callbackFaults;

    /// <inheritdoc/>
    public void Submit(AudioFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_initialized)
        {
            if (!_readyForInit)
                throw new InvalidOperationException("OHAudio 输出尚未初始化，无法提交音频帧。");
            // 惰性初始化：解码器输出采样率/声道数可能在首帧才回填，OpenAsync 时刻尚未显式 Initialize。
            // 按首帧携带的真实输出格式创建渲染器；已 arm 的 preroll 由 TryStartPreroll 在预填充达标后启动设备。
            if (frame.SampleRate <= 0 || frame.Channels <= 0)
                throw new InvalidOperationException("OHAudio 输出尚未初始化，且音频帧未携带有效采样率/声道数。");
            Initialize(frame.SampleRate, frame.Channels);
        }
        if (_renderer == IntPtr.Zero)
            throw new InvalidOperationException("OHAudio 输出尚未初始化，无法提交音频帧。");
        if (frame.Channels != _channels)
            throw new ArgumentException($"音频帧声道数 {frame.Channels} 与输出配置 {_channels} 不匹配。", nameof(frame));
        if (frame.SampleRate != _sampleRate)
            throw new ArgumentException($"音频帧采样率 {frame.SampleRate} 与输出配置 {_sampleRate} 不匹配。", nameof(frame));

        // 流格式固定 S16LE：S16 直传；S32/F32 经 PcmS16 归一到 S16（租用缓冲，不接管帧所有权）。
        int byteLength = frame.FrameCount * frame.Channels * 2; // S16 目标字节数

        // 本遍播放锚点：首个提交帧的媒体 PTS（Flush/重播后复位，下一帧重新锚定）
        Interlocked.CompareExchange(ref _anchorMediaTicks, frame.Timestamp.Ticks, long.MinValue);

        if (frame.SampleFormat == SampleFormat.S16)
        {
            if (frame.Data.Length < byteLength)
                throw new ArgumentException($"音频帧数据不足：期望 {byteLength} 字节，实际 {frame.Data.Length} 字节。", nameof(frame));

            ReadOnlySpan<byte> src = frame.Data.Span[..byteLength];
            if (_volume >= 0.999f)
            {
                WriteToRing(src);
                return;
            }

            // 软件增益：S16 样本缩放到租用缓冲（与 AAudio / Apple AudioUnit 一致）
            byte[] gainBuffer = ArrayPool<byte>.Shared.Rent(byteLength);
            try
            {
                Span<byte> dst = gainBuffer.AsSpan(0, byteLength);
                src.CopyTo(dst);
                PcmGain.ApplyS16(dst, _volume);
                WriteToRing(dst);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(gainBuffer);
            }
            return;
        }

        byte[] rented = ArrayPool<byte>.Shared.Rent(byteLength);
        try
        {
            Span<byte> dst = rented.AsSpan(0, byteLength);
            Span<short> samples = MemoryMarshal.Cast<byte, short>(dst);
            PcmS16.ConvertTo(frame.Data.Span, samples, frame.SampleFormat);
            if (_volume < 0.999f)
                PcmGain.ApplyS16(dst, _volume);
            WriteToRing(dst);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>按采样率与帧字节数分配整帧容量的环形缓冲（初始化路径调用）。</summary>
    private void AllocateRing(int sampleRate)
    {
        int capacityFrames = (int)Math.Max(1L, (long)sampleRate * RingBufferMs / 1000);
        _ring = new byte[capacityFrames * _bytesPerFrame];
        _readPos = _writePos = _count = 0;
    }

    private void WriteToRing(ReadOnlySpan<byte> src)
    {
        int offset = 0;
        lock (_gate)
        {
            while (offset < src.Length)
            {
                while (_count == _ring.Length)
                {
                    if (!Monitor.Wait(_gate, SubmitTimeoutMs))
                        throw new TimeoutException("OHAudio 输出缓冲写入超时（2 秒内渲染回调未释放空间）。");
                    ObjectDisposedException.ThrowIf(_disposed, this);
                }

                int toWrite = Math.Min(_ring.Length - _count, src.Length - offset);
                int firstSegment = Math.Min(toWrite, _ring.Length - _writePos);
                src.Slice(offset, firstSegment).CopyTo(_ring.AsSpan(_writePos));
                if (toWrite > firstSegment)
                    src.Slice(offset + firstSegment, toWrite - firstSegment).CopyTo(_ring.AsSpan(0));

                _writePos = (_writePos + toWrite) % _ring.Length;
                _count += toWrite;
                offset += toWrite;
            }
        }
        // 起播预填充：首段真实 PCM 达标即自动 Start（幂等；非 preroll 期空转）
        TryStartPreroll();
    }

    /// <summary>渲染回调（设备回调线程）：从环形缓冲拉取 PCM，不足部分补零静音。</summary>
    /// <remarks>实时线程禁止阻塞与向外抛异常：全体 try/catch 兜底，失败时整段清零并返回 VALID。</remarks>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnWriteData(IntPtr renderer, IntPtr userData, IntPtr audioData, int audioDataSize)
    {
        OHAudioOutput? output = null;
        try
        {
            if (audioData == IntPtr.Zero || audioDataSize <= 0)
                return AudioDataCallbackResultValid;
            if (userData != IntPtr.Zero && GCHandle.FromIntPtr(userData).Target is OHAudioOutput target)
            {
                output = target;
                Interlocked.Increment(ref output._callbackCount);
                if (!output._disposed)
                {
                    output.FillDeviceBuffer((byte*)audioData, audioDataSize);
                    return AudioDataCallbackResultValid;
                }
            }
            new Span<byte>((void*)audioData, audioDataSize).Clear();
            return AudioDataCallbackResultValid;
        }
        catch
        {
            if (output is not null)
                Interlocked.Increment(ref output._callbackFaults);
            try
            {
                if (audioData != IntPtr.Zero && audioDataSize > 0)
                    new Span<byte>((void*)audioData, audioDataSize).Clear();
            }
            catch { /* 实时线程不得向外抛 */ }
            return AudioDataCallbackResultValid;
        }
    }

    private void FillDeviceBuffer(byte* dstPtr, int byteCount)
    {
        var dst = new Span<byte>(dstPtr, byteCount);
        int copied = 0;
        lock (_gate)
        {
            if (_bytesPerFrame > 0 && _count > 0)
            {
                int toCopy = Math.Min(byteCount, _count);
                toCopy -= toCopy % _bytesPerFrame; // 只消费整帧
                if (toCopy > 0)
                {
                    int firstSegment = Math.Min(toCopy, _ring.Length - _readPos);
                    _ring.AsSpan(_readPos, firstSegment).CopyTo(dst);
                    if (toCopy > firstSegment)
                        _ring.AsSpan(0, toCopy - firstSegment).CopyTo(dst[firstSegment..]);
                    _readPos = (_readPos + toCopy) % _ring.Length;
                    _count -= toCopy;
                    copied = toCopy;
                    Monitor.PulseAll(_gate);
                }
            }
        }

        if (copied < byteCount)
            dst[copied..].Clear(); // 欠载：不足部分补零静音

        if (_bytesPerFrame > 0)
        {
            Interlocked.Add(ref _framesRendered, copied / _bytesPerFrame);
            Interlocked.Add(ref _silenceFrames, (byteCount - copied) / _bytesPerFrame);
        }
    }
}
