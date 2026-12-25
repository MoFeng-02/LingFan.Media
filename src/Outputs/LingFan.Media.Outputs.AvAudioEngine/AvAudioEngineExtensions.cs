namespace LingFan.Media.Outputs.AVAudioEngine;

/// <summary>保留旧名称的 iOS 输出注册入口。</summary>
public static class AvAudioEngineExtensions
{
    /// <summary>以旧名称注册 iOS RemoteIO AudioUnit 输出；不创建 AVAudioEngine。</summary>
    /// <param name="builder">媒体构建器。</param>
    /// <returns>构建器，供链式注册。</returns>
    /// <exception cref="PlatformNotSupportedException">当前平台不是 iOS。</exception>
    public static MediaBuilder AddAvAudioEngineOutput(this MediaBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (!OperatingSystem.IsIOS())
            throw new PlatformNotSupportedException("iOS RemoteIO AudioUnit 输出仅支持 iOS。");
        builder.Services.AddSingleton<IAudioOutputFactory, AvAudioEngineOutputFactory>();
        return builder;
    }
}
