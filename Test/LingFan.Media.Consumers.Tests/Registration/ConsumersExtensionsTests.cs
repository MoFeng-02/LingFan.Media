using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace LingFan.Media.Consumers.Tests.Registration;

/// <summary>
/// 无头注册扩展的 DI 形状：<c>AddHeadlessRenderer()</c> / <c>AddSilentAudioOutput()</c>
/// 注册 NoOp 工厂、不引入 GPU 设备上下文，且为 Singleton。
/// </summary>
/// <remarks>
/// 失效面：无头注册若误注册具体渲染器/音频设备工厂，或引入 GPU 设备上下文，
/// 会让「无窗口 / 无 GPU / 无声卡」的服务端与 CI 场景在初始化期触碰原生设备而失败。
/// </remarks>
public sealed class ConsumersExtensionsTests
{
    private static ServiceProvider BuildHeadless()
    {
        var services = new ServiceCollection();
        services.AddLingFanMedia()
                .AddHeadlessRenderer()
                .AddSilentAudioOutput();
        return services.BuildServiceProvider();
    }

    /// <summary>AddHeadlessRenderer 注册 NoOp 视频渲染器工厂。</summary>
    [Fact]
    public void AddHeadlessRenderer_RegistersNoOpRendererFactory()
    {
        using ServiceProvider sp = BuildHeadless();

        IVideoRendererFactory factory = sp.GetRequiredService<IVideoRendererFactory>();

        factory.Should().BeOfType<NoOpVideoRendererFactory>();
        factory.Create().Should().BeOfType<NoOpVideoRenderer>();
    }

    /// <summary>AddSilentAudioOutput 注册 NoOp 音频输出工厂。</summary>
    [Fact]
    public void AddSilentAudioOutput_RegistersNoOpAudioOutputFactory()
    {
        using ServiceProvider sp = BuildHeadless();

        IAudioOutputFactory factory = sp.GetRequiredService<IAudioOutputFactory>();

        factory.Should().BeOfType<NoOpAudioOutputFactory>();
        factory.Create().Should().BeOfType<NoOpAudioOutput>();
    }

    /// <summary>无头不主动创建 GPU 设备上下文，也不移除调用方已注册的设备能力。</summary>
    [Fact]
    public void Headless_DoesNotRegisterGpuDeviceContext()
    {
        using ServiceProvider sp = BuildHeadless();

        sp.GetService<IGpuDeviceContext>().Should().BeNull("未注册 GPU 设备时无头仍应保持纯托管回退");
    }

    /// <summary>工厂为 Singleton：两次解析同一实例。</summary>
    [Fact]
    public void HeadlessFactories_AreSingleton()
    {
        using ServiceProvider sp = BuildHeadless();

        sp.GetRequiredService<IVideoRendererFactory>().Should()
            .BeSameAs(sp.GetRequiredService<IVideoRendererFactory>());
        sp.GetRequiredService<IAudioOutputFactory>().Should()
            .BeSameAs(sp.GetRequiredService<IAudioOutputFactory>());
    }

    /// <summary>null 构建器抛参数异常。</summary>
    [Fact]
    public void AddHeadlessRenderer_NullBuilder_Throws()
    {
        var act = () => ConsumersExtensions.AddHeadlessRenderer(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    /// <summary>null 构建器抛参数异常（音频侧）。</summary>
    [Fact]
    public void AddSilentAudioOutput_NullBuilder_Throws()
    {
        var act = () => ConsumersExtensions.AddSilentAudioOutput(null!);

        act.Should().Throw<ArgumentNullException>();
    }
}
