using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.FFmpeg;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using LingFan.Media.Renderers.D3D11;
using LingFan.Media.Sources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FfmpegPlaybackProbe;

/// <summary>
/// 最小可验证播放程序：在<b>带控制台窗口的独立真实进程</b>里跑 LingFan.Media 的 <b>FFmpeg 后端生产链路</b>
/// （MediaPlayer + FFmpeg 解封装 + FFmpeg 解码），逐秒输出可观测指标，用于验证 HEVC 等经 ffmpeg 后端
/// 能否端到端解码（含 D3D11VA 零拷贝硬件路径）。
/// </summary>
/// <remarks>
/// <para>与 MF 探针分工：MF 后端无法在当前进程激活 Store HEVC MFT（GPL/静态约束）；本工具用 FFmpeg 后端
/// 独立验证 HEVC 解码，是「HEVC 在 Windows 走 ffmpeg 后端」的最小测试。</para>
/// <para>LGPL 合规：FFmpeg 经本项目的自写原生绑定（<c>LingFan.Media.Backends.FFmpeg.Interop</c>）在运行时<b>动态加载</b>共享 DLL，
/// 不静态合并；DLL 来自合规的 BtbN lgpl-shared 构建（见仓库 ThirdParty/ffmpeg 与说明）。</para>
/// <para>用法：</para>
/// <code>
/// dotnet run --project Tools\FfmpegPlaybackProbe
/// dotnet run --project Tools\FfmpegPlaybackProbe -- -v            // Debug 级日志
/// dotnet run --project Tools\FfmpegPlaybackProbe -- --hw          // 启用 D3D11VA 零拷贝硬件解码
/// dotnet run --project Tools\FfmpegPlaybackProbe -- --hw --gpu-retain  // 硬解 + GPU 帧所有权验收
/// dotnet run --project Tools\FfmpegPlaybackProbe -- --hw --gpu-copy --evidence-dir "path/to/ev"  // 硬解 + GPU 独立副本验收
/// dotnet run --project Tools\FfmpegPlaybackProbe -- --file "path/to/x.mp4"
/// </code>
/// </remarks>
internal static partial class Program
{
    private static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(500);


    private static string? ParseOption(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    /// <summary>优先用输出目录下随工程复制的 Resources\Video\m1.mp4。</summary>
    private static string? ResolveDefaultMedia()
    {
        string local = Path.Combine(AppContext.BaseDirectory, "Resources", "Video", "m1.mp4");
        if (File.Exists(local)) return local;
        var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "Resources", "Video", "m1.mp4");
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        return null;
    }
}
