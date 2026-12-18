using System.Runtime.CompilerServices;

namespace LingFan.Media.Outputs.OHAudio;

// 初始化与原生渲染器创建（部分类，由 OHAudioOutput.cs 按职责拆分，编译期等价）。
internal sealed unsafe partial class OHAudioOutput
{
    /// <inheritdoc/>
    public Task InitializeAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();
        OHAudioRuntime.EnsureOpenHarmony();
        if (_readyForInit)
            throw new InvalidOperationException("OHAudio 输出已初始化，请勿重复调用 InitializeAsync。");
        _readyForInit = true;
        return Task.CompletedTask; // 契约方法：无真实 I/O 可 await，非伪异步
    }

    /// <inheritdoc/>
    public void Initialize(int sampleRate, int channels)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_readyForInit)
            throw new InvalidOperationException("InitializeAsync 尚未调用，无法 Initialize。");
        if (_initialized)
            throw new InvalidOperationException("OHAudio 输出已初始化，请先 Dispose 再重新初始化。");
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate), "采样率必须大于 0。");
        if (channels <= 0)
            throw new ArgumentOutOfRangeException(nameof(channels), "声道数必须大于 0。");

        _sampleRate = sampleRate;
        _channels = channels;
        _bytesPerFrame = channels * 2; // S16 交错
        AllocateRing(sampleRate);
        ResetCounters();

        IntPtr builder = IntPtr.Zero;
        try
        {
            int ret = OH_AudioStreamBuilder_Create(out builder, StreamTypeRenderer);
            if (ret != OhAudioOk || builder == IntPtr.Zero)
                throw new InvalidOperationException($"OH_AudioStreamBuilder_Create 失败，code={ret}。");

            CheckResult(OH_AudioStreamBuilder_SetSamplingRate(builder, sampleRate), "OH_AudioStreamBuilder_SetSamplingRate");
            CheckResult(OH_AudioStreamBuilder_SetChannelCount(builder, channels), "OH_AudioStreamBuilder_SetChannelCount");
            ulong layout = OHAudioChannelLayout.For(channels);
            if (layout != 0)
                CheckResult(OH_AudioStreamBuilder_SetChannelLayout(builder, layout), "OH_AudioStreamBuilder_SetChannelLayout");
            CheckResult(OH_AudioStreamBuilder_SetSampleFormat(builder, SampleFormatS16LE), "OH_AudioStreamBuilder_SetSampleFormat");
            CheckResult(OH_AudioStreamBuilder_SetEncodingType(builder, EncodingTypeRaw), "OH_AudioStreamBuilder_SetEncodingType");
            CheckResult(OH_AudioStreamBuilder_SetLatencyMode(builder, LatencyModeNormal), "OH_AudioStreamBuilder_SetLatencyMode");

            // 渲染回调：UnmanagedCallersOnly 静态方法 + GCHandle 用户数据（AOT 安全，零反射）
            _selfHandle = GCHandle.Alloc(this, GCHandleType.Normal);
            IntPtr callback = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, int, int>)&OnWriteData;
            CheckResult(OH_AudioStreamBuilder_SetRendererWriteDataCallback(builder, callback, GCHandle.ToIntPtr(_selfHandle)),
                "OH_AudioStreamBuilder_SetRendererWriteDataCallback");

            ret = OH_AudioStreamBuilder_GenerateRenderer(builder, out _renderer);
            if (ret != OhAudioOk || _renderer == IntPtr.Zero)
                throw new InvalidOperationException($"OH_AudioStreamBuilder_GenerateRenderer 失败，code={ret}。");
        }
        catch
        {
            ReleaseRenderer();
            if (_selfHandle.IsAllocated)
                _selfHandle.Free();
            _renderer = IntPtr.Zero;
            throw;
        }
        finally
        {
            if (builder != IntPtr.Zero)
                _ = OH_AudioStreamBuilder_Destroy(builder);
        }

        // 设备延迟（初始化时读取一次；API 缺失或读取失败按 0 计，仅少扣设备段延迟）
        try
        {
            if (OH_AudioRenderer_GetLatency(_renderer, LatencyTypeAll, out int latencyMs) == OhAudioOk
                && latencyMs >= 0 && latencyMs <= MaxDeviceLatencyMs)
                _deviceLatencySeconds = latencyMs / 1000.0;
        }
        catch (EntryPointNotFoundException) { }

        // 不在此启动播放：起播走 BeginStreamingAsync 预填充，首段真实 PCM 达标后再 Start
        _initialized = true;
        _logger.LogInformation(
            "[OHAUDIO] 渲染器已创建：{Rate}Hz/{Channels}ch S16 缓冲={CapacityFrames}帧 设备延迟={Latency:F1}ms",
            sampleRate, channels, _ring.Length / _bytesPerFrame, _deviceLatencySeconds * 1000.0);
    }

    private static void CheckResult(int result, string api)
    {
        if (result != OhAudioOk)
            throw new InvalidOperationException($"{api} 失败，code={result}。");
    }
}
