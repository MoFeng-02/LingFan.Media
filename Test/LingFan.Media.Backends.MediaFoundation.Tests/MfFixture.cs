using LingFan.Media.Abstractions;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace LingFan.Media.Backends.MediaFoundation.Tests;

/// <summary>MediaFoundation 集成测试集合：共享同一 DI 容器，避免重复 MFStartup 全局状态。</summary>
[CollectionDefinition(Name)]
public sealed class MfCollection : ICollectionFixture<MfFixture>
{
    /// <summary>集合名。</summary>
    public const string Name = "mf-native";
}

/// <summary>
/// MediaFoundation 集成测试夹具：按「软件路径」构建 DI 容器——
/// 关闭硬件加速（<see cref="MediaPlayerOptions.EnableHardwareAcceleration"/> = false，解码器跳过 DXVA）
/// 并关闭 SourceReader 解码融合（压缩包交给自管 MFT，由软件解码器解码）。
/// </summary>
public sealed class MfFixture : IDisposable
{
    private ServiceProvider? _softwareProvider;

    /// <summary>软件路径的共享服务容器（首次访问时构建）。</summary>
    public IServiceProvider Services => EnsureProvider();

    /// <summary>创建一个新的媒体播放器实例（每个测试独立）。</summary>
    /// <returns>由共享容器创建的播放器。</returns>
    public IMediaPlayer CreatePlayer() => Services.GetRequiredService<IMediaPlayer>();

    /// <summary>取 MF 解封装工厂（本容器只注册了 MF 后端）。</summary>
    public IMediaDemuxerFactory DemuxerFactory => Services.GetServices<IMediaDemuxerFactory>().Single();

    /// <summary>取 MF 视频解码工厂。</summary>
    public IVideoDecoderFactory VideoDecoderFactory => Services.GetServices<IVideoDecoderFactory>().Single();

    /// <summary>取 MF 音频解码工厂。</summary>
    public IAudioDecoderFactory AudioDecoderFactory => Services.GetServices<IAudioDecoderFactory>().Single();

    /// <summary>取流工厂（文件源 → 媒体流）。</summary>
    public IMediaStreamFactory StreamFactory => Services.GetRequiredService<IMediaStreamFactory>();

    private IServiceProvider EnsureProvider()
    {
        if (_softwareProvider != null)
            return _softwareProvider;

        var services = new ServiceCollection();
        services.AddLogging();
        services.Configure<MediaPlayerOptions>(o => o.EnableHardwareAcceleration = false);
        services.AddLingFanMedia()
            .AddMediaFoundation(o => o.EnableReaderDecodeFusion = false)
            .AddHeadlessRenderer()
            .AddSilentAudioOutput();

        _softwareProvider = services.BuildServiceProvider();
        return _softwareProvider;
    }

    /// <summary>释放共享容器。</summary>
    public void Dispose() => _softwareProvider?.Dispose();
}
