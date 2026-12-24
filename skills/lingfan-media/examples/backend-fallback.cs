// 需要：Windows 目标工程（net10.0-windows），并启用平台兼容性分析。
//   dotnet new console -n BackendFallback
//   dotnet add BackendFallback package LingFan.Media.Extensions
//   dotnet add BackendFallback package LingFan.Media.Backends.FFmpeg
//   dotnet add BackendFallback package LingFan.Media.Backends.MediaFoundation
//   dotnet add BackendFallback package LingFan.Media.Sources
//   dotnet add BackendFallback package LingFan.Media.Consumers
// 将 BackendFallback.csproj 的 TargetFramework 改为 net10.0-windows。
// FFmpeg 原生库须随应用部署。

using LingFan.Media.Abstractions;
using LingFan.Media.Backends.FFmpeg;
using LingFan.Media.Backends.MediaFoundation;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using LingFan.Media.Sources;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();

// 默认工厂按注册顺序尝试后端，并记住某个容器与编码组合上次成功的后端。
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddMediaFoundation()
        .AddHeadlessRenderer()
        .AddSilentAudioOutput();

await using ServiceProvider provider = services.BuildServiceProvider();
IMediaPlayerFactory factory = provider.GetRequiredService<IMediaPlayerFactory>();

await using IMediaPlayer player = factory.Create();

await player.OpenAsync(new FileMediaSource("path/to/video.mp4"), CancellationToken.None);
await player.PlayAsync();

// StopAsync 只发出停止请求；完整释放由 await using 完成。
await player.StopAsync(CancellationToken.None);

// 要强制指定后端而非回退，解析对应工厂并使用接受显式后端组的
// IMediaPlayerFactory.Create(...) 重载。
