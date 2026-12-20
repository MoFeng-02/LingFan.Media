using LingFan.Media.Abstractions;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace LingFan.Media.Backends.FFmpeg.Integration.Tests;

/// <summary>FFmpeg 原生集成测试集合：共享同一 DI 容器，避免重复初始化 FFmpeg 全局状态。</summary>
[CollectionDefinition(Name)]
public sealed class NativeMediaCollection : ICollectionFixture<NativeMediaFixture>
{
    /// <summary>集合名。</summary>
    public const string Name = "ffmpeg-native";
}

/// <summary>
/// 原生集成测试夹具：构建一次 DI 容器，供各测试解析播放器与后端工厂。
/// </summary>
public sealed class NativeMediaFixture : IDisposable
{
    private ServiceProvider? _provider;

    /// <summary>共享服务容器（首次访问时按当前环境定位原生库并构建）。</summary>
    public IServiceProvider Services => EnsureProvider();

    /// <summary>创建一个新的媒体播放器实例（每个测试独立）。</summary>
    /// <returns>由共享容器创建的播放器。</returns>
    public IMediaPlayer CreatePlayer() => Services.GetRequiredService<IMediaPlayer>();

    /// <summary>取 FFmpeg 解封装工厂（本容器只注册了 FFmpeg 后端）。</summary>
    public IMediaDemuxerFactory DemuxerFactory => Services.GetServices<IMediaDemuxerFactory>().Single();

    /// <summary>取 FFmpeg 视频解码工厂。</summary>
    public IVideoDecoderFactory VideoDecoderFactory => Services.GetServices<IVideoDecoderFactory>().Single();

    /// <summary>取 FFmpeg 音频解码工厂。</summary>
    public IAudioDecoderFactory AudioDecoderFactory => Services.GetServices<IAudioDecoderFactory>().Single();

    private IServiceProvider EnsureProvider()
    {
        if (_provider != null)
            return _provider;

        string libraryDirectory = NativeTestEnvironment.RequireLibraryDirectory();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLingFanMedia()
            .AddFFmpeg(options => options.FFmpegLibraryPath = libraryDirectory)
            .AddHeadlessRenderer()
            .AddSilentAudioOutput();

        _provider = services.BuildServiceProvider();
        return _provider;
    }

    /// <summary>释放共享容器。</summary>
    public void Dispose() => _provider?.Dispose();
}
