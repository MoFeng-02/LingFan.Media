using System.Buffers;
using System.Runtime.Versioning;

using LingFan.Media.Outputs.Shared.Pcm;

namespace LingFan.Media.Outputs.OpenAL;

/// <summary>
/// 数据通路分部：Submit 归一入队、AL_BUFFERS_PROCESSED 轮询背压与已消费缓冲回收。
/// </summary>
[SupportedOSPlatform("windows")]
[SupportedOSPlatform("linux")]
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("android")]
internal sealed unsafe partial class OpenALOutput
{
    /// <summary>最大在途缓冲数（背压上限）：超过则 Submit 阻塞等待消费。</summary>
    private const int MaxInFlightBuffers = 8;

    /// <summary>Submit 背压轮询超时（毫秒）。</summary>
    private const int BackpressureTimeoutMs = 2000;

    // 在途缓冲队列（FIFO，与 OpenAL 出队顺序一致）：缓冲句柄 + 该缓冲帧数。
    private readonly Queue<QueuedBuffer> _pending = new();

    /// <inheritdoc/>
    public void Submit(AudioFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ObjectDisposedException.ThrowIf(_disposed, this);
        ThrowIfSubmissionCanceled();
        // 惰性初始化（与 WasapiRenderLoop 同契约）：FFmpeg/AAC 等场景 OpenAsync 时刻采样率未知
        // （OutputSampleRate=0，见 MediaPlayer.OpenAsync 的显式初始化守卫），首个真实帧携带
        // 采样率/声道数，在此按真实值打开设备（背压依赖真实设备参数）。
        if (_readyForInit && !_initialized)
        {
            if (frame.SampleRate <= 0 || frame.Channels <= 0)
                throw new InvalidOperationException("OpenAL 输出尚未初始化，且音频帧未携带有效采样率/声道数。");
            Initialize(frame.SampleRate, frame.Channels);
        }
        if (!_initialized || _source == 0)
            throw new InvalidOperationException("OpenAL 输出尚未初始化，无法提交音频帧。");
        if (frame.Channels != _channels)
            throw new ArgumentException($"音频帧声道数 {frame.Channels} 与输出配置 {_channels} 不匹配。", nameof(frame));
        if (frame.SampleRate != _sampleRate)
            throw new ArgumentException($"音频帧采样率 {frame.SampleRate} 与输出配置 {_sampleRate} 不匹配。", nameof(frame));

        int frameCount = frame.FrameCount;
        int sampleCount = frameCount * _channels;
        int s16ByteLength = sampleCount * 2; // S16 目标字节数

        // S16 直传；S32/F32 归一到 S16（经租用缓冲）
        if (frame.SampleFormat == SampleFormat.S16)
        {
            // 直传路径把 s16ByteLength 原样交给原生 alBufferData：数据长度不足时原生会越界读，
            // 此处必须先校验。
            if (frame.Data.Length < s16ByteLength)
                throw new ArgumentException($"音频帧数据不足：期望 {s16ByteLength} 字节，实际 {frame.Data.Length} 字节。", nameof(frame));
            fixed (byte* p = frame.Data.Span)
            {
                QueueConvertedFrame(p, s16ByteLength, frameCount, frame.Timestamp);
            }
        }
        else
        {
            byte[] rented = ArrayPool<byte>.Shared.Rent(s16ByteLength);
            try
            {
                Span<short> dst = MemoryMarshal.Cast<byte, short>(rented.AsSpan(0, s16ByteLength));
                PcmS16.ConvertTo(frame.Data.Span, dst, frame.SampleFormat);
                fixed (byte* p = rented)
                {
                    QueueConvertedFrame(p, s16ByteLength, frameCount, frame.Timestamp);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    /// <summary>
    /// 将已转换好的 S16 PCM 入队播放（含背压等待 + 动态缓冲生成）。
    /// </summary>
    /// <param name="pcm">待提交的 PCM 数据。</param>
    /// <param name="byteLength">PCM 数据长度（字节）。</param>
    /// <param name="frameCount">PCM 帧数。</param>
    /// <param name="timestamp">首帧媒体时间戳，用于定位后的播放时钟重锚。</param>
    private void QueueConvertedFrame(byte* pcm, int byteLength, int frameCount, TimeSpan timestamp)
    {
        // 背压：在途缓冲达上限时，等待至少一个缓冲被消费
        if (_pending.Count >= MaxInFlightBuffers)
        {
            WaitForProcessedBuffers();
        }

        uint buf = 0;
        OpenALInterop.alGenBuffers(1, &buf);
        OpenALInterop.alBufferData(buf, _alFormat, (IntPtr)pcm, byteLength, _sampleRate);
        OpenALInterop.alSourceQueueBuffers(_source, 1, &buf);

        _pending.Enqueue(new QueuedBuffer(buf, frameCount));
        _submittedFrames += frameCount;
        Interlocked.CompareExchange(ref _anchorMediaTicks, timestamp.Ticks, long.MinValue);

        // 源可能因队列耗尽而 STOPPED，确保持续播放
        OpenALInterop.alGetSourcei(_source, OpenALInterop.AL_SOURCE_STATE, out int state);
        if (state != OpenALInterop.AL_PLAYING)
        {
            OpenALInterop.alSourcePlay(_source);
            Console.Error.WriteLine($"[OPENAL-TRACE] alSourcePlay（此前 state=0x{state:X}）");
        }
        _clockRunning = true;
    }

    /// <summary>
    /// 阻塞等待至少一个缓冲被消费（AL_BUFFERS_PROCESSED 轮询背压）。
    /// 出队的缓冲计入 _consumedFrames 并删除，避免泄漏。
    /// </summary>
    private void WaitForProcessedBuffers()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            ThrowIfSubmissionCanceled();
            OpenALInterop.alGetSourcei(_source, OpenALInterop.AL_BUFFERS_PROCESSED, out int processed);
            if (processed > 0)
            {
                DrainProcessedBuffers(processed);
                return;
            }

            if (sw.ElapsedMilliseconds > BackpressureTimeoutMs)
            {
                // 最终检查一次（防误判）
                OpenALInterop.alGetSourcei(_source, OpenALInterop.AL_BUFFERS_PROCESSED, out processed);
                if (processed > 0)
                {
                    DrainProcessedBuffers(processed);
                    return;
                }
                throw new TimeoutException(
                    $"OpenAL 缓冲等待超时（{BackpressureTimeoutMs}ms），音频设备可能已停止或卡死。");
            }

            // 背压轮询（同步阻塞，非伪异步）：OpenAL 为推送式，无事件句柄
            Thread.Sleep(1);
        }
    }

    /// <summary>
    /// 出队指定数量已消费缓冲，计入 _consumedFrames 并删除。FIFO 与 _pending 顺序一致。
    /// 消费步进落锚（QPC）供 GetPlaybackPosition 做步进间 1x 实时插值。
    /// </summary>
    private void DrainProcessedBuffers(int count, bool countConsumed = true)
    {
        if (count <= 0) return;
        Span<uint> bufArr = count <= 64 ? stackalloc uint[count] : new uint[count];
        fixed (uint* p = bufArr)
        {
            OpenALInterop.alSourceUnqueueBuffers(_source, count, p);
        }

        bool stepped = false;
        for (int i = 0; i < count; i++)
        {
            if (_pending.Count == 0) break;
            var qb = _pending.Dequeue();
            if (countConsumed)
                _consumedFrames += qb.Frames;
            _lastStepBufferFrames = qb.Frames;
            stepped = true;
            uint b = qb.Buffer;
            OpenALInterop.alDeleteBuffers(1, &b);
        }
        if (stepped)
            Volatile.Write(ref _lastStepQpc, System.Diagnostics.Stopwatch.GetTimestamp());
    }

    private void ThrowIfSubmissionCanceled()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_paused)
            throw new OperationCanceledException("OpenAL 输出已暂停或停止。");
    }

    private readonly struct QueuedBuffer
    {
        public readonly uint Buffer;
        public readonly int Frames;

        public QueuedBuffer(uint buffer, int frames)
        {
            Buffer = buffer;
            Frames = frames;
        }
    }
}
