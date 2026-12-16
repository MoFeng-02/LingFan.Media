using System.Runtime.Versioning;

namespace LingFan.Media.Outputs.CoreAudio;

/// <summary>
/// CoreAudio 音频输出工厂（macOS / Mac Catalyst 真实实现）。
/// </summary>
/// <remarks>
/// <para>DI 生命周期：Singleton 工厂。<see cref="CoreAudioOutput"/> 是 Session 级对象，由工厂 Create() 每次新建。</para>
/// <para>Create() 为同步操作，手动 new，无 I/O。</para>
/// <para>平台边界：仅 macOS / Mac Catalyst 有效；其余平台上创建实例本身无副作用，实际调用时抛 <see cref="PlatformNotSupportedException"/>。</para>
/// </remarks>
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("maccatalyst")]
public sealed class CoreAudioOutputFactory : IAudioOutputFactory
{
    /// <inheritdoc/>
    public IAudioOutput Create() => new CoreAudioOutput();
}
