namespace LingFan.Media.Outputs.AppleAudioUnit;

/// <summary>iOS RemoteIO AudioUnit 输出的注册方法。</summary>
public static class IOSAudioUnitExtensions
{
    /// <summary>注册 iOS RemoteIO AudioUnit 输出。</summary>
    /// <param name="builder">媒体构建器。</param>
    /// <returns>构建器，供链式注册。</returns>
    /// <exception cref="PlatformNotSupportedException">当前平台不是 iOS。</exception>
    public static MediaBuilder AddIOSAudioUnitOutput(this MediaBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (!OperatingSystem.IsIOS())
            throw new PlatformNotSupportedException("iOS RemoteIO AudioUnit 输出仅支持 iOS。");
        builder.Services.AddSingleton<IAudioOutputFactory, IOSAudioUnitOutputFactory>();
        return builder;
    }
}
