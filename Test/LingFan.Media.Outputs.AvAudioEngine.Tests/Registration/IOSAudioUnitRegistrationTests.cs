using LingFan.Media.Composition;
using LingFan.Media.Extensions;
using LingFan.Media.Outputs.AppleAudioUnit;
using LingFan.Media.Outputs.AVAudioEngine;
using Microsoft.Extensions.DependencyInjection;

namespace LingFan.Media.Outputs.AvAudioEngine.Tests.Registration;

/// <summary>
/// iOS RemoteIO 输出注册入口的契约测试（注册面在任何宿主平台都可验证）。
/// </summary>
/// <remarks>
/// 失效面：注册入口的错误契约。平台门禁失效会让非 iOS 宿主静默注册到不可用输出，
/// 参数门禁失效会让 null 构建器抛出难以定位的空引用而不是参数异常。
/// 工厂注册本身只在 iOS 成立（SupportedOSPlatform 限定），由 iOS 侧验收覆盖。
/// </remarks>
public sealed class IOSAudioUnitRegistrationTests
{
    /// <summary>非 iOS 宿主上新入口必须显式拒绝，而不是注册后在播放期才失败。</summary>
    [Fact]
    public void AddIOSAudioUnitOutput_RejectsNonIosHost()
    {
        if (OperatingSystem.IsIOS()) return;

        ServiceCollection services = new();
        Action act = () => services.AddLingFanMedia().AddIOSAudioUnitOutput();
        act.Should().Throw<PlatformNotSupportedException>();
    }

    /// <summary>非 iOS 宿主上旧名称入口同样必须显式拒绝。</summary>
    [Fact]
    public void AddAvAudioEngineOutput_RejectsNonIosHost()
    {
        if (OperatingSystem.IsIOS()) return;

        ServiceCollection services = new();
        Action act = () => services.AddLingFanMedia().AddAvAudioEngineOutput();
        act.Should().Throw<PlatformNotSupportedException>();
    }

    /// <summary>新入口不接受 null 构建器。</summary>
    [Fact]
    public void AddIOSAudioUnitOutput_ThrowsOnNullBuilder()
    {
        MediaBuilder? builder = null;
        Action act = () => builder!.AddIOSAudioUnitOutput();
        act.Should().Throw<ArgumentNullException>();
    }

    /// <summary>旧名称入口不接受 null 构建器。</summary>
    [Fact]
    public void AddAvAudioEngineOutput_ThrowsOnNullBuilder()
    {
        MediaBuilder? builder = null;
        Action act = () => builder!.AddAvAudioEngineOutput();
        act.Should().Throw<ArgumentNullException>();
    }
}
