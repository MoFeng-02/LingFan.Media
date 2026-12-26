using System.Runtime.Versioning;

namespace LingFan.Media.Outputs.AVAudioEngine;

/// <summary>iOS RemoteIO AudioUnit 输出的历史名称兼容入口。</summary>
/// <remarks>
/// 实际实现为 <see cref="AppleAudioUnit.IOSAudioUnitOutput"/>，不创建 AVAudioEngine。
/// 新代码请使用 <see cref="AppleAudioUnit.IOSAudioUnitOutput"/>。
/// </remarks>
[SupportedOSPlatform("ios")]
public sealed class AvAudioEngineOutput : AppleAudioUnit.IOSAudioUnitOutput
{
}
