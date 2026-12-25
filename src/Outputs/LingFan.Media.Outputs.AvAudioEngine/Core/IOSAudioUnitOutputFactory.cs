using System.Runtime.Versioning;

namespace LingFan.Media.Outputs.AppleAudioUnit;

/// <summary>iOS RemoteIO AudioUnit 输出的会话工厂。</summary>
[SupportedOSPlatform("ios")]
public sealed class IOSAudioUnitOutputFactory : IAudioOutputFactory
{
    /// <inheritdoc/>
    public IAudioOutput Create() => new IOSAudioUnitOutput();
}
