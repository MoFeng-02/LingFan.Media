using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Outputs.OpenSLES;

// OpenSlesOutput 的 时钟与收尾段（GetPlaybackPosition/ResetPlaybackClock/ApplyVolume/Dispose，部分类，由 OpenSlesOutput.cs 按职责拆分，编译期等价）。
internal sealed unsafe partial class OpenSlesOutput
{
    /// <inheritdoc/>
    /// <remarks>
    /// 主时钟 = 首帧媒体 PTS 锚点 + 已消费采样数/采样率（消费记账，等价 AudioTrack.playbackHeadPosition）。
    /// 不读 SLPlayItf::GetPosition——该 API 在部分厂商设备上返回半冻结值，
    /// 若读取它，主时钟推进会 远小于 墙钟 -> 视频帧永久 Wait、画面冻结而音频照常（详见字段区注释）。
    /// 记账时钟的性质：消费严格 1x 实时（单调）、暂停自然冻结、欠载自然停摆——主时钟所需全部性质。
    /// 步进值经 1x 实时插值平滑（封顶一个缓冲时长，见字段区注释），消除呈现时刻的阶梯量化；
    /// 暂停/欠载时封顶使时钟自然冻结，单调性不受影响。
    /// 线程安全：Interlocked/Volatile 读写，视频管线线程高频轮询无锁。
    /// </remarks>
    public TimeSpan GetPlaybackPosition()
    {
        long anchor = Interlocked.Read(ref _anchorMediaTicks);
        if (anchor == long.MinValue || _sampleRate <= 0)
            return TimeSpan.Zero; // 尚无音频提交：主时钟保持 0（视频首帧门控期内）
        // seqlock 式一致性读：consumed 与 stepQpc 必须来自同一次步进——步进落在两次读取间隙
        // 会使插值在新 consumed 上叠加至多一个缓冲时长的锯齿（呈现时刻抖动的直接来源）。
        // 写序（回调线程）= 先 consumed 后 stepQpc，故两次 stepQpc 相同即 consumed 一致。
        long stepQpcFirst = Volatile.Read(ref _lastStepQpc);
        long consumed = Interlocked.Read(ref _framesConsumed);
        long stepQpc = Volatile.Read(ref _lastStepQpc);
        if (stepQpc != stepQpcFirst)
        {
            consumed = Interlocked.Read(ref _framesConsumed);
            stepQpc = stepQpcFirst;
        }
        long consumedTicks = (long)(consumed * (double)TimeSpan.TicksPerSecond / _sampleRate);
        long baseTicks = anchor + consumedTicks;
        int bufferSamples = _lastBufferSamples;
        if (!_clockRunning || stepQpc == 0 || bufferSamples <= 0)
            return TimeSpan.FromTicks(baseTicks); // 未步进/暂停：退回纯记账值（行为与插值前一致）
        // 插值：距最近一次步进的真实流逝，封顶一个缓冲时长（欠载/回调停摆时不越过在途音频）。
        double elapsedMs = System.Diagnostics.Stopwatch.GetElapsedTime(stepQpc).TotalMilliseconds;
        double capMs = bufferSamples * 1000.0 / _sampleRate;
        double interpMs = Math.Clamp(elapsedMs, 0, capMs);
        return TimeSpan.FromTicks(baseTicks + (long)(interpMs * TimeSpan.TicksPerMillisecond));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// 重播（Ended->Playing）主时钟归零：仅重置记账（不动设备状态——SetPlayState(STOPPED) 会重绕
    /// BufferQueue 播放头导致残留缓冲重放爆音）。残留缓冲的完成回调因样本队列已清、不再计入新周期。
    /// </remarks>
    public void ResetPlaybackClock()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Interlocked.Exchange(ref _anchorMediaTicks, long.MinValue);
        Interlocked.Exchange(ref _framesConsumed, 0);
        _inFlightSamples.Clear(); // 与在途缓冲同步清空（Flush/重建路径亦然）
        _clockRunning = false;
        Volatile.Write(ref _lastStepQpc, 0);
        _lastBufferSamples = 0;
        _pacePrevStepQpc = 0; // 重置后首个间隔无前值，跳过（防 Flush/重播间隙被误计欠载）
    }

    /// <inheritdoc/>
    public TimeSpan Latency
    {
        get
        {
            if (!_initialized || _sampleRate <= 0 || _lastBufferSamples <= 0) return TimeSpan.Zero;
            // 估算：在途缓冲深度 x 单缓冲时长（最近完成缓冲的采样数）。
            // 旧实现 MaxInFlightBuffers/_sampleRate 单位错误（缓冲"个数"除以"采样/秒"，差缓冲时长倍数）。
            return TimeSpan.FromSeconds((double)(MaxInFlightBuffers * _lastBufferSamples) / _sampleRate);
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
            ApplyVolume();
        }
    }

    private void ApplyVolume()
    {
        if (_volumeItf == IntPtr.Zero) return;
        // 0.0~1.0 -> millibel：0dB(1.0) 到约 -30dB(0.03)；0 视为静音用极小 mB
        int mb = _volume <= 0.001f ? -6000 : (int)(Math.Log10(_volume) * 2000);
        mb = Math.Clamp(mb, -6000, 0);
        var setVol = GetVTable<SLResult_ShortDelegate>(_volumeItf, SLOT_Volume_SetVolumeLevel);
        setVol(_volumeItf, (short)mb); // SLmillibel = SLint16
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        ReleaseNdkObjects();

        // 释放缓冲池
        while (_freeBuffers.TryDequeue(out IntPtr b)) Marshal.FreeHGlobal(b);
        while (_inFlightBuffers.TryDequeue(out IntPtr b)) Marshal.FreeHGlobal(b);
        if (_thisHandle.IsAllocated) _thisHandle.Free();
        _bqCallback = null;

        _initialized = false;
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask; // 契约方法：无 I/O 可 await，非伪异步
    }

    private static void ThrowIfNotAndroid()
    {
        if (!OperatingSystem.IsAndroid())
            throw new PlatformNotSupportedException("OpenSL ES 输出仅支持 Android。");
    }

    // NDK 结构体（Sequential，匹配 NDK OpenSLES.h 布局）

    [StructLayout(LayoutKind.Sequential)]
    private struct SLDataLocatorAndroidSimpleBufferQueue
    {
        public uint LocatorType;
        public uint NumBuffers;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SLDataFormatPcm
    {
        public uint FormatType;
        public uint NumChannels;
        public uint SamplesPerSec;   // milliHz
        public uint BitsPerSample;
        public uint ContainerSize;
        public uint ChannelMask;
        public uint Endianness;
        // 注意：NDK 的 SLDataFormat_PCM 仅 7 字段（28 字节，OpenSLES.h:356-364）；
        // representation 属扩展格式 SLAndroidDataFormat_PCM_EX（formatType=SL_ANDROID_DATAFORMAT_PCM_EX=4），
        // 标准 PCM 格式无此字段，加会多出 4 字节污染布局。
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SLDataLocatorOutputMix
    {
        public uint LocatorType;
        public IntPtr OutputMix;       // SLObjectItf = void**
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SLDataSource
    {
        public IntPtr PLocator;
        public IntPtr PFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SLDataSink
    {
        public IntPtr PLocator;
        public IntPtr PFormat;
    }
}
