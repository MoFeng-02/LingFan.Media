using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.MediaFoundation;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using LingFan.Media.Outputs.Wasapi;
using LingFan.Media.Sources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MediaPlaybackProbe;

/// <summary>
/// 最小可验证播放程序：在<b>带控制台窗口的独立真实进程</b>里跑 LingFan.Media 的<b>生产链路</b>
/// （MediaPlayer + MediaFoundation 解码 + 真实 WASAPI 出声），逐秒输出可观测指标。
/// </summary>
/// <remarks>
/// <para>与 <c>WasapiDriverProbe</c> 的分工：后者用官方 <c>[ComImport]</c> 绕开本仓代码、只定性「机器/driver 行不行」；
/// 本工具恰恰相反——<b>完整走生产代码路径</b>，用于定位「生产管道在第几秒、哪一环出问题」。</para>
/// <para>相比 <c>dotnet test</c> 的关键优势：</para>
/// <list type="number">
///   <item>测试工程注入的是 <c>NullLoggerFactory</c>，生产代码里所有 <c>LogWarning</c>（含「批量提交跳过单帧（背压超时）」）
///     全部进黑洞；本工具挂真实 Console Logger，这些告警<b>直接可见</b>。</item>
///   <item>testhost.exe 是无窗口进程，音频会话归属与前台判定都受其影响；本工具是带控制台窗口的普通进程，环境干扰更少。</item>
///   <item>逐窗口打印提交速率，能精确指出「第几秒开始不再供给」，而非只看最终断言的一个总数。</item>
/// </list>
/// <para>用法：</para>
/// <code>
/// dotnet run --project src\Tools\MediaPlaybackProbe
/// dotnet run --project src\Tools\MediaPlaybackProbe -- -v            // Debug 级日志（含格式协商、时钟等细节）
/// dotnet run --project src\Tools\MediaPlaybackProbe -- --category    // 启用 IAudioClient2 会话分类做对照
/// dotnet run --project src\Tools\MediaPlaybackProbe -- --file "path/to/x.mp4"
/// </code>
/// </remarks>
internal static partial class Program
{
    /// <summary>指标采样窗口。</summary>
    private static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(500);



}
