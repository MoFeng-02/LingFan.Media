namespace LingFan.Media.Outputs.OHAudio;

/// <summary>
/// OHAudio 音频输出 DI 注册扩展方法（OpenHarmony / HarmonyOS）。
/// </summary>
/// <remarks>
/// <para>使用模式：<code>services.AddLingFanMedia().AddOHAudioOutput()</code></para>
/// <para>注册的是工厂（Singleton），不是实例：<see cref="OHAudioOutput"/> 是 Session 级对象，由工厂 Create() 每次新建。</para>
/// <para>注册本身不触碰原生库，可在任意平台调用；平台门控在输出实例的 <c>InitializeAsync</c>，
/// 非 OpenHarmony 运行时抛 <see cref="PlatformNotSupportedException"/>。</para>
/// </remarks>
public static class OHAudioExtensions
{
    /// <summary>
    /// 注册 OHAudio 音频输出（OpenHarmony / HarmonyOS，API 12+）。
    /// </summary>
    /// <param name="builder">媒体构建器。</param>
    /// <returns>构建器（链式调用）。</returns>
    public static MediaBuilder AddOHAudioOutput(this MediaBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddSingleton<IAudioOutputFactory, OHAudioOutputFactory>();
        return builder;
    }
}
