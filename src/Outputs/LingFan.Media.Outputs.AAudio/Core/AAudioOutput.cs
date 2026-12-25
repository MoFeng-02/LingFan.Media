using System.Runtime.Versioning;

namespace LingFan.Media.Outputs.AAudio;

/// <summary>
/// AAudio 音频输出（Android API 26+），平台扩展。
/// </summary>
/// <remarks>
/// <para>职责：通过 Android NDK AAudio API 播放 PCM 数据（libaaudio.so）。
/// Android 8.0（API 26）起可用；低版本由宿主注册 OpenSL ES。</para>
/// <para><b>异步策略</b>：</para>
/// <list type="bullet">
/// <item><see cref="InitializeAsync"/>：接口契约，平台校验后返回 <see cref="Task.CompletedTask"/>。
/// 无 I/O 可 await，<b>非伪异步</b>（不加 <c>async</c> 关键字、方法体无 <c>await</c>）。</item>
/// <item><see cref="Initialize"/>：同步，创建 StreamBuilder、打开流并启动。全部为 NDK 同步原生调用。</item>
/// <item><see cref="Submit"/>：同步边界（原生调用），<c>AAudioStream_write</c> 阻塞式写入自带背压（带超时）。</item>
/// <item><see cref="Pause"/>/<see cref="Resume"/>/<see cref="Flush"/>：同步，requestPause/requestStart/requestFlush。</item>
/// <item><see cref="GetPlaybackPosition"/>：同步，以首帧媒体时间戳为锚点，加上设备已消费帧数（自锚定起算）换算时间。</item>
/// <item><see cref="Dispose"/>：同步快速释放，requestStop + close。</item>
/// <item><see cref="DisposeAsync"/>：接口契约，委托 <see cref="Dispose"/> + 返回 <see cref="ValueTask.CompletedTask"/>，非伪异步。</item>
/// </list>
/// <para><b>音量</b>：AAudio 无原生音量 API，采用软件增益（S16 样本缩放，写入前应用）。</para>
/// <para><b>所有权</b>：Submit 不接管帧所有权、不 Dispose 帧，调用方负责 Return 到 FramePool 或 Dispose。</para>
/// <para><b>AOT 兼容</b>：sealed 类；纯 C API 直接 <c>LibraryImport</c>，零 COM、零反射、零动态代码。</para>
/// <para><b>平台边界</b>：仅 Android（API 26+）有效；非 Android 调用抛 <see cref="PlatformNotSupportedException"/>。编译期跨平台可编译。</para>
/// </remarks>
[SupportedOSPlatform("Android")]
internal sealed unsafe partial class AAudioOutput : IAudioOutput
{
    private IntPtr _stream;
    private bool _readyForInit; // InitializeAsync 已完成
    private bool _initialized;
    private bool _disposed;
    private int _sampleRate;
    private int _channels;
    private float _volume = 1.0f;
    private volatile bool _paused;
    private long _anchorMediaTicks = long.MinValue;
    private long _playbackFramesOrigin;
    private readonly object _clockGate = new();
    private readonly object _nativeGate = new();
    private const int FlushStatePollCount = 50;
    private const int FlushStatePollMs = 2;

    /// <inheritdoc/>
    public Task InitializeAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();
        ThrowIfNotAndroid();
        if (_readyForInit)
            throw new InvalidOperationException("AAudio 输出已初始化，请勿重复调用 InitializeAsync。");
        _readyForInit = true;
        return Task.CompletedTask; // 契约方法：无真实 I/O await，非伪异步
    }

    /// <inheritdoc/>
    public void Initialize(int sampleRate, int channels)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_nativeGate)
        {
            if (!_readyForInit)
                throw new InvalidOperationException("InitializeAsync 尚未调用，无法 Initialize。");
            if (_initialized)
                throw new InvalidOperationException("AAudio 输出已初始化，请先 Dispose 再重新初始化。");
            if (sampleRate <= 0)
                throw new ArgumentOutOfRangeException(nameof(sampleRate), "采样率必须大于 0。");
            if (channels <= 0)
                throw new ArgumentOutOfRangeException(nameof(channels), "声道数必须大于 0。");

            _sampleRate = sampleRate;
            _channels = channels;

            IntPtr builder = IntPtr.Zero;
            try
            {
                int ret = AAudio_createStreamBuilder(out builder);
                if (ret != AAUDIO_OK || builder == IntPtr.Zero)
                    throw new InvalidOperationException($"AAudio_createStreamBuilder 失败，code={ret}。");

                AAudioStreamBuilder_setDirection(builder, AAUDIO_DIRECTION_OUTPUT);
                AAudioStreamBuilder_setSampleRate(builder, sampleRate);
                AAudioStreamBuilder_setChannelCount(builder, channels);
                AAudioStreamBuilder_setFormat(builder, AAUDIO_FORMAT_PCM_I16);
                AAudioStreamBuilder_setPerformanceMode(builder, AAUDIO_PERFORMANCE_MODE_LOW_LATENCY);

                ret = AAudioStreamBuilder_openStream(builder, out _stream);
                if (ret != AAUDIO_OK || _stream == IntPtr.Zero)
                    throw new InvalidOperationException($"AAudioStreamBuilder_openStream 失败，code={ret}。");

                ret = AAudioStream_requestStart(_stream);
                if (ret != AAUDIO_OK)
                    throw new InvalidOperationException($"AAudioStream_requestStart 失败，code={ret}。");

                _initialized = true;
            }
            catch
            {
                if (_stream != IntPtr.Zero) { _ = AAudioStream_close(_stream); _stream = IntPtr.Zero; }
                throw;
            }
            finally
            {
                if (builder != IntPtr.Zero) _ = AAudioStreamBuilder_delete(builder);
            }

        }
    }

    /// <inheritdoc/>
    public void Pause()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _paused = true;
        if (!_initialized || _stream == IntPtr.Zero) return;
        lock (_nativeGate)
            ThrowIfNativeFailed(AAudioStream_requestPause(_stream), "requestPause");
    }

    /// <inheritdoc/>
    public void Resume()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _paused = false;
        if (!_initialized || _stream == IntPtr.Zero) return;
        lock (_nativeGate)
            ThrowIfNativeFailed(AAudioStream_requestStart(_stream), "requestStart");
    }

    /// <inheritdoc/>
    public void Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_initialized || _stream == IntPtr.Zero) return;
        // requestFlush 仅在 OPEN、PAUSED、FLUSHED、STOPPED 状态生效；requestPause 是异步请求，须确认状态后再清队。
        Pause();
        lock (_nativeGate)
        {
            bool flushed = false;
            for (int attempt = 0; attempt < FlushStatePollCount && !flushed; attempt++)
            {
                int state = AAudioStream_getState(_stream);
                if (state == AAUDIO_STREAM_STATE_PAUSED || state == AAUDIO_STREAM_STATE_OPEN
                    || state == AAUDIO_STREAM_STATE_FLUSHED || state == AAUDIO_STREAM_STATE_STOPPED)
                {
                    ThrowIfNativeFailed(AAudioStream_requestFlush(_stream), "requestFlush");
                    flushed = true;
                }
                else
                {
                    Thread.Sleep(FlushStatePollMs);
                }
            }
            if (!flushed)
                throw new TimeoutException("AAudio 流未在限定时间内进入可清队状态。");
        }
        lock (_clockGate)
        {
            _anchorMediaTicks = long.MinValue;
            _playbackFramesOrigin = AAudioStream_getFramesRead(_stream);
        }
    }

    /// <inheritdoc/>
    public TimeSpan GetPlaybackPosition()
    {
        if (!_initialized || _stream == IntPtr.Zero || _sampleRate <= 0) return TimeSpan.Zero;
        long framesRead = AAudioStream_getFramesRead(_stream);
        lock (_clockGate)
        {
            if (_anchorMediaTicks == long.MinValue) return TimeSpan.Zero;
            return TimeSpan.FromTicks(_anchorMediaTicks + (long)(Math.Max(0, framesRead - _playbackFramesOrigin)
                * (double)TimeSpan.TicksPerSecond / _sampleRate));
        }
    }

    /// <inheritdoc/>
    public TimeSpan Latency
    {
        get
        {
            if (!_initialized || _stream == IntPtr.Zero || _sampleRate <= 0) return TimeSpan.Zero;
            int bufferFrames = AAudioStream_getBufferSizeInFrames(_stream);
            return bufferFrames <= 0 ? TimeSpan.Zero : TimeSpan.FromSeconds((double)bufferFrames / _sampleRate);
        }
    }

    /// <inheritdoc/>
    public TimeSpan CurrentLatency
    {
        get
        {
            if (!_initialized || _stream == IntPtr.Zero || _sampleRate <= 0) return TimeSpan.Zero;
            long written = AAudioStream_getFramesWritten(_stream);
            long read = AAudioStream_getFramesRead(_stream);
            return written <= read ? TimeSpan.Zero : TimeSpan.FromSeconds((double)(written - read) / _sampleRate);
        }
    }

    /// <inheritdoc/>
    public float Volume
    {
        get => _volume;
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _volume = Math.Clamp(value, 0.0f, 1.0f);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _paused = true;

        lock (_nativeGate)
        {
            if (_stream != IntPtr.Zero)
            {
                try
                {
                    _ = AAudioStream_requestStop(_stream);
                    _ = AAudioStream_close(_stream);
                }
                catch { /* 忽略释放错误 */ }
                _stream = IntPtr.Zero;
            }
            _initialized = false;
            _readyForInit = false;

        }
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask; // 契约方法：无 I/O 可 await，非伪异步
    }

    private static void ThrowIfNotAndroid()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26))
            throw new PlatformNotSupportedException("AAudio 输出仅支持 Android（API 26+）。");
    }

    private static void ThrowIfNativeFailed(int result, string operation)
    {
        if (result != AAUDIO_OK)
            throw new InvalidOperationException($"AAudio {operation} 失败，code={result}。");
    }
}
