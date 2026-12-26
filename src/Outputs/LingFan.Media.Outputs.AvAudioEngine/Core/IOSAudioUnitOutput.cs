using System.Runtime.Versioning;

namespace LingFan.Media.Outputs.AppleAudioUnit;

/// <summary>iOS RemoteIO AudioUnit 音频输出。</summary>
/// <remarks>
/// <para>本实现直接使用 AudioToolbox RemoteIO AudioUnit，不创建或驱动 AVAudioEngine。</para>
/// <para>每次创建对应一个播放会话，<see cref="Dispose"/> 释放音频单元和环形缓冲。</para>
/// </remarks>
[SupportedOSPlatform("ios")]
public class IOSAudioUnitOutput : IAudioOutput
{
    private readonly AudioUnitEngine _engine = new(AudioUnitEngine.SubTypeRemoteIO, "IOSAudioUnit(RemoteIO)");

    /// <inheritdoc/>
    public Task InitializeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ThrowIfNotIOS();
        _engine.MarkReady();
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public void Initialize(int sampleRate, int channels)
    {
        ThrowIfNotIOS();
        _engine.Initialize(sampleRate, channels);
    }

    /// <inheritdoc/>
    public void Submit(AudioFrame frame) => _engine.Submit(frame);

    /// <inheritdoc/>
    public ValueTask BeginStreamingAsync(CancellationToken ct) => _engine.BeginStreaming(ct);

    /// <inheritdoc/>
    public void Pause() => _engine.Pause();

    /// <inheritdoc/>
    public void Resume() => _engine.Resume();

    /// <inheritdoc/>
    public void Flush() => _engine.Flush();

    /// <inheritdoc/>
    public void ResetPlaybackClock() => _engine.ResetPlaybackClock();

    /// <inheritdoc/>
    public TimeSpan GetPlaybackPosition() => _engine.GetPlaybackPosition();

    /// <inheritdoc/>
    public TimeSpan Latency => _engine.Latency;

    /// <inheritdoc/>
    public TimeSpan CurrentLatency => _engine.CurrentLatency;

    /// <inheritdoc/>
    public float Volume
    {
        get => _engine.Volume;
        set => _engine.Volume = value;
    }

    /// <inheritdoc/>
    public void Dispose() => _engine.Dispose();

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    private static void ThrowIfNotIOS()
    {
        if (!OperatingSystem.IsIOS())
            throw new PlatformNotSupportedException("iOS RemoteIO AudioUnit 输出仅支持 iOS。");
    }
}
