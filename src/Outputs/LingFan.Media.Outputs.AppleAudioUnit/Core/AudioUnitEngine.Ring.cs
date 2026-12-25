using System.Buffers;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

using LingFan.Media.Apple.Shared;
using LingFan.Media.Outputs.Shared.Pcm;

namespace LingFan.Media.Outputs.AppleAudioUnit;

/// <summary>
/// 数据通路分部：Submit 背压写入、渲染回调拉取与 S16 软件增益（环形缓冲，回调与 Submit 经 _gate 同步）。
/// </summary>
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("ios")]
[SupportedOSPlatform("maccatalyst")]
public sealed unsafe partial class AudioUnitEngine
{
    // 环形缓冲（托管，回调与 Submit 经 _gate 同步）
    private readonly object _gate = new();
    private byte[] _ring = [];
    private int _readPos;
    private int _writePos;
    private int _count;

    /// <summary>提交音频帧：软件增益后写入环形缓冲（满时阻塞背压，2 秒超时）。同步边界（原生调用）；不接管帧所有权。</summary>
    /// <param name="frame">待提交的音频帧。</param>
    /// <exception cref="OperationCanceledException">输出已暂停、正在清空或已释放，提交被取消。</exception>
    public void Submit(AudioFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ObjectDisposedException.ThrowIf(_disposed, this);
        ThrowIfSubmissionCanceled();
        // 惰性初始化（与 OpenAL/OHAudio 同契约）：解码器输出采样率/声道数可能首帧才回填，
        // OpenAsync 时刻未显式 Initialize；首个真实帧携带的参数即设备打开参数。
        if (_readyForInit && !_initialized)
        {
            if (frame.SampleRate <= 0 || frame.Channels <= 0)
                throw new InvalidOperationException($"{_displayName} 输出尚未初始化，且音频帧未携带有效采样率/声道数。");
            Initialize(frame.SampleRate, frame.Channels);
        }
        if (!_initialized || _audioUnit == IntPtr.Zero)
            throw new InvalidOperationException($"{_displayName} 输出尚未初始化，无法提交音频帧。");
        if (frame.Channels != _channels)
            throw new ArgumentException($"音频帧声道数 {frame.Channels} 与输出配置 {_channels} 不匹配。", nameof(frame));
        if (frame.SampleRate != _sampleRate)
            throw new ArgumentException($"音频帧采样率 {frame.SampleRate} 与输出配置 {_sampleRate} 不匹配。", nameof(frame));

        // 流格式固定 lpcm S16：S16 直传；S32/F32 经 PcmS16 归一到 S16（租用缓冲，不接管帧所有权）。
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

            // 软件增益：S16 样本缩放到租用缓冲（与 AAudio 一致）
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

    private void WriteToRing(ReadOnlySpan<byte> src)
    {
        int offset = 0;
        lock (_gate)
        {
            ThrowIfSubmissionCanceled();
            while (offset < src.Length)
            {
                while (_count == _ring.Length)
                {
                    if (!Monitor.Wait(_gate, SubmitTimeoutMs))
                        throw new TimeoutException($"{_displayName} 输出缓冲写入超时（2 秒内渲染回调未释放空间）。");
                    ThrowIfSubmissionCanceled();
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

    /// <summary>把控制线程触发的暂停或停止转换为音频管线的正常取消。</summary>
    private void ThrowIfSubmissionCanceled()
    {
        if (_paused)
            throw new OperationCanceledException("音频输出已暂停或停止。");
    }

    /// <summary>渲染回调（CoreAudio 实时线程）：从环形缓冲拉取 PCM，不足补零静音。</summary>
    /// <remarks>UnmanagedCallersOnly 默认 Cdecl；AURenderCallback 在 Apple 平台为 C 调用约定，一致。
    /// 回调内任何托管异常都会穿透原生边界致 SIGABRT——全体 try/catch 兜底（实时线程绝不让异常逃逸）。</remarks>
    [UnmanagedCallersOnly]
    private static int RenderCallback(IntPtr refCon, IntPtr ioActionFlags, IntPtr inTimeStamp,
        uint inBusNumber, uint inNumberFrames, AppleRuntime.AudioBufferList* ioData)
    {
        try
        {
            return RenderCallbackCore(refCon, inNumberFrames, ioData);
        }
        catch (Exception ex)
        {
            // 实时线程异常兜底：记录一次后返回错误码（CoreAudio 会停拉但不崩进程）
            Console.WriteLine($"[AU-DIAG] RenderCallback 异常: {ex.GetType().Name}: {ex.Message}");
            return -1;
        }
    }

    private static unsafe int RenderCallbackCore(IntPtr refCon, uint inNumberFrames, AppleRuntime.AudioBufferList* ioData)
    {
        if (ioData == null)
            return NoErr;

        var engine = GCHandle.FromIntPtr(refCon).Target as AudioUnitEngine;
        AppleRuntime.AudioBuffer* buffers = &ioData->mBuffers;

        for (uint i = 0; i < ioData->mNumberBuffers; i++)
        {
            AppleRuntime.AudioBuffer* buf = buffers + i;
            if (buf->mData == IntPtr.Zero || buf->mDataByteSize == 0)
                continue;

            var dst = new Span<byte>((void*)buf->mData, (int)buf->mDataByteSize);
            int copied = 0;

            if (engine is not null && !engine._disposed)
            {
                lock (engine._gate)
                {
                    int toCopy = Math.Min(dst.Length, engine._count);
                    int firstSegment = Math.Min(toCopy, engine._ring.Length - engine._readPos);
                    engine._ring.AsSpan(engine._readPos, firstSegment).CopyTo(dst);
                    if (toCopy > firstSegment)
                        engine._ring.AsSpan(0, toCopy - firstSegment).CopyTo(dst[firstSegment..]);

                    engine._readPos = (engine._readPos + toCopy) % Math.Max(engine._ring.Length, 1);
                    engine._count -= toCopy;
                    copied = toCopy;
                    Monitor.PulseAll(engine._gate);
                }

                if (engine._bytesPerFrame > 0)
                    Interlocked.Add(ref engine._framesRendered, copied / engine._bytesPerFrame);
            }

            if (copied < dst.Length)
                dst[copied..].Clear(); // underrun -> 静音
        }

        return NoErr;
    }

}
