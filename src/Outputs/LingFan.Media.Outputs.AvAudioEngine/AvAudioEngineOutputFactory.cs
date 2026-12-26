using System.Runtime.Versioning;

namespace LingFan.Media.Outputs.AVAudioEngine;

/// <summary>旧命名空间下的 iOS 输出工厂，创建 RemoteIO AudioUnit 兼容类型。</summary>
[SupportedOSPlatform("ios")]
public sealed class AvAudioEngineOutputFactory : IAudioOutputFactory
{
    /// <inheritdoc/>
    public IAudioOutput Create() => new AvAudioEngineOutput();
}
