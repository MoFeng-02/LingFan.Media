using LingFan.Media.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace PlaybackProbe;

/// <summary>
/// 开箱即用示例 / 标准测试入口：演示「一个 IMediaPlayer 接口 + DI 注入 -> 直接可用，无头有头均可」。
/// </summary>
/// <remarks>
/// <para><b>设计取向</b>：库只负责调度已注册的后端接口，自身不知道任何后端 / GPU。
/// 注册几个后端就按注册顺序逐个试，运行时单次判断失败即回退下一顺位（不预探测、不硬编码能力表）。
/// 命中即缓存，后续同样源直接命中；都不行抛 <see cref="MediaBackendUnsupportedException"/>。</para>
/// <para><b>无头 / 有头同一接口</b>：无头 = 订阅 <see cref="IMediaPlayer.VideoFrameAvailable"/> 做数据消费；
/// 有头 = 在 UI 框架里把同一事件接到控件级 Present Sink。两者都走同一条无头管线，只是渲染/输出注册不同。</para>
/// <para><b>帧计算零假设</b>：逐帧转发真实 <see cref="VideoFrame.Timestamp"/> / <see cref="VideoFrame.Duration"/>，
/// 30/60/120fps 自适应完全由 Core 管线基于时间戳完成，本示例与中间层绝不引入「帧计数x固定间隔」。</para>
/// <para>用法：</para>
/// <code>
/// dotnet run --project src\\Tools\\PlaybackProbe
/// dotnet run --project src\\Tools\\PlaybackProbe -- --file "Resources/Video/m1.mp4"   // H264/MP4：MF 直接命中
/// dotnet run --project src\\Tools\\PlaybackProbe -- --file "xxx.webm"                  // WebM：MF 失败->回退 ffmpeg
/// dotnet run --project src\\Tools\\PlaybackProbe -- --file "xxx.hevc.mp4"              // HEVC：MF 失败->回退 ffmpeg
/// dotnet run --project src\\Tools\\PlaybackProbe -- --sound                           // 真实 WASAPI 出声（默认静音）
/// dotnet run --project src\\Tools\\PlaybackProbe -- --gpu                             // 用 D3D11 渲染器（默认无头 NoOp）
/// dotnet run --project src\\Tools\\PlaybackProbe -- --repeat                          // 同一源开两次，演示缓存命中
/// dotnet run --project src\\Tools\\PlaybackProbe -- --no-fusion                       // MF 零拷贝定界：关解码一体，走自管 MFT
/// dotnet run --project src\\Tools\\PlaybackProbe -- --fastest                         // 无头批量处理：关同步与实时节流，尽快输出
/// dotnet run --project src\\Tools\\PlaybackProbe -- --analyze                         // 无头帧消费：对每帧算平均亮度（数据分析示例）
/// </code>
/// </remarks>
internal static partial class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (!ProbeOptions.TryParse(args, out var options, out int exitCode))
            return exitCode;

        Console.WriteLine("=== LingFan.Media 开箱即用示例（多后端自动回退 + 数据消费） ===");
        if (!File.Exists(options.File))
        {
            Console.WriteLine($"找不到媒体文件：{options.File}（用 --file 指定；WebM/HEVC 可演示回退）");
            return 2;
        }
        PrintRunConfiguration(options);
        Console.WriteLine();

        await using var services = BuildServices(options);
        IBackendRegistry registry = services.GetRequiredService<IBackendRegistry>();
        Console.WriteLine($"已注册后端（回退顺序）: {string.Join(" > ", registry.Backends.Select(b => b.Name))}");
        Console.WriteLine();

        var player = services.GetRequiredService<IMediaPlayer>();
        if (options.Fastest)
        {
            // 无头批量处理：关音视频同步与实时节流，帧尽快输出（转码 / 离线 ML）。
            player.Mode = ProcessingMode.Fastest;
            Console.WriteLine("处理模式  : Fastest（无头批量处理：关同步、关实时节流，尽快输出）");
        }

        using var sinks = ProbeSinks.Create(options, player);
        var run = new ProbeRun(player, sinks, options);
        int result = await run.ExecuteAsync(services);
        PrintReport(sinks, run);
        return result;
    }
}
