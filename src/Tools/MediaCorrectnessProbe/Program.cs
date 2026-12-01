using System.Diagnostics;
using System.Text;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.MediaFoundation;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using LingFan.Media.Sources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MediaCorrectnessProbe;

/// <summary>
/// 最小可验证程序 <b>b2</b>：<b>无头解码正确性</b>（真实 MF 解码 -> NoOp 渲染 + 静音输出，<b>不碰音频设备</b>）。
/// </summary>
/// <remarks>
/// <para>对应单元测试 <c>MediaCorrectnessProbeTests.Probe_VideoM1_HeadlessDecode_VerifiesVideoAndAudioCorrectness</c>。</para>
///
/// <para><b>存在意义（排除力）</b>：本工程<b>不引用 Outputs</b>，音频走 NoOp 静音输出，
/// 因此 WASAPI 完全不在链路里。判定结果纯粹反映「解封装 + 解码」是否正确：</para>
/// <list type="bullet">
///   <item>全绿 + 落盘 WAV 完整有声 则 解码链路 100% 无辜，任何「听不到 / 花屏」只可能在渲染/输出侧。</item>
///   <item>WAV 后半段静音或联系表花屏 则 责任在解码或源文件，与 WASAPI / D3D11 无关。</item>
/// </list>
///
/// <para><b>相对测试的关键增强</b>：</para>
/// <list type="number">
///   <item>产出 <c>decoded.wav</c>——测试只画波形图，本程序把解码 PCM 原样落盘，可直接用播放器听。
///     这是「WAV 完整有声吗」这一问题最干净的答案（不掺任何 WASAPI 因素）。</item>
///   <item>逐秒进度 + 逐窗口音频电平（dBFS），能指出「第几秒开始解码出静音」。</item>
///   <item>视频帧<b>采样保留</b>（默认每 40 帧留 1 张，上限 24 张），避免整片 NV12 常驻内存吃掉数 GB；
///     但 PTS 单调性与尺寸一致性仍覆盖<b>全部</b>帧。</item>
///   <item>挂真实 Console Logger + 逐条 PASS/FAIL + 进程退出码（0 全绿 / 1 有失败）。</item>
/// </list>
///
/// <para>用法：</para>
/// <code>
/// dotnet run --project src\Tools\MediaCorrectnessProbe
/// dotnet run --project src\Tools\MediaCorrectnessProbe -- --file "path/to/x.mp4" -v
/// dotnet run --project src\Tools\MediaCorrectnessProbe -- --out "path/to/out" --keep-every 20
/// </code>
/// </remarks>
internal static partial class Program
{
    private static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(1);



}
