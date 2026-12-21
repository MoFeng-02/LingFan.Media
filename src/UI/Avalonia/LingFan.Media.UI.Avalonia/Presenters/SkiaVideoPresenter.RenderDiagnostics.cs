using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.UI.Avalonia;

// 渲染统计与帧号水印职责段（部分类，按职责拆分，编译期等价）：阶段耗时采样、节流日志、帧率水印字库。
public sealed partial class SkiaVideoPresenter
{
    // 分体计时（仅诊断，不影响算法）：累计呈现段各子步骤耗时，周期报平均，定位卡顿瓶颈。
    // 一律用 double 毫秒累加，不用 TimeSpan.Ticks：Stopwatch.Frequency 在 Windows 为 1e7、
    // 在 Linux/Android 为 1e9，把 TimeSpan.Ticks 交给 Stopwatch.GetElapsedTime(0, x)
    // 会按频率比例缩放，非 Windows 上读数偏小一个数量级。
    private int _convertSamples;
    private double _convertMs;
    private double _lockWaitMs;
    private double _rentMs;
    private double _presentTotalMs;
    // 转换性能采样间隔。取小值 8：呈现帧率极低的场景（CPU 软渲）下大阈值永远达不到，
    // 诊断形同虚设；小间隔才能尽早拿到 YUV->BGRA 真实耗时（用于区分「转换慢」与「等时钟/等队列」）。
    private const int ConvertLogInterval = 8;
    // 位图 Lock+拷贝耗时诊断（区分「像素转换慢」与「位图上传/等 vsync 慢」）。
    private int _uploadSamples;
    private double _uploadMs;
    private const int UploadLogInterval = 30;
    // 渲染线程整帧计时：Render() 自身的耗时、DrawImage 耗时，以及两次 Render 的调用间隔。
    // 三者的关系直接回答「上屏 fps 是谁限的」：间隔大而自身耗时小，说明合成器/调度在等；
    // 自身耗时长，说明渲染线程自己就是瓶颈。
    private int _renderSamples;
    private double _renderMs;
    private double _drawMs;
    /// <summary>两次 Render 的调用间隔累加，存裸 Stopwatch 时间戳差（与 Frequency 同单位，可直接换算）。</summary>
    private long _renderGapTicks;
    private long _lastRenderTs;
    private const int RenderLogInterval = 30;
    private static bool _diagOnce;
    private static ILogger? _diagLogger;
    /// <summary>首帧渲染输出 BGRA 统计一次性标志（验证 YUV->BGRA 转换结果）。</summary>
    private static bool _renderDiagLogged;
    private readonly ILogger? _logger;

    // 全链路指纹诊断序号（定位画面异常时，传输链路中哪一段被覆写）。
    private int _fpSeq;
    private int _fpRenderSeq;

    /// <summary>指纹采样节流：前 6 帧全采（覆盖起播瞬态），之后每 60 帧一采。</summary>
    private static bool FpDue(int seq) => seq < 6 || (seq % 60) == 0;

    // 帧水印诊断
    // 用途：把「帧序号 + 色标条 + 竖条纹」直接烧进 staging 左上角，肉眼截屏即可判定画面异常的归属：
    //   · 序号连续递增       时序正常，问题在**像素内容本身**
    //   · 序号回跳/重复/跳号 时序错乱（丢帧、乱序、缓冲轮转）
    //   · 色标条偏色         YUV->RGB 矩阵或色彩区间错误
    //   · 竖条纹变斜/错位    行距（stride）处理错误
    // 诊断开关默认关闭 —— 水印会遮挡画面且每帧多写大量像素。
    // static readonly 而非 const：调用点保留完整分支（false 时运行时跳过），避免 const 折叠
    // 产生 CS0162 不可达代码（TreatWarningsAsErrors 下即编译错误），重开诊断只改这一处。
    private static readonly bool FrameWatermark = false;
    private int _presentSeq;

    /// <summary>5x7 点阵数字字形（'1' 为亮点），行优先，每个数字 35 个字符（7 行 x 5 列）。</summary>
    private static readonly string[] DigitFont =
    {
        "01110" + "10001" + "10001" + "10001" + "10001" + "10001" + "01110", // 0
        "00100" + "01100" + "00100" + "00100" + "00100" + "00100" + "01110", // 1
        "01110" + "10001" + "00001" + "00010" + "00100" + "01000" + "11111", // 2
        "11111" + "00010" + "00100" + "00010" + "00001" + "10001" + "01110", // 3
        "00010" + "00110" + "01010" + "10010" + "11111" + "00010" + "00010", // 4
        "11111" + "10000" + "11110" + "00001" + "00001" + "10001" + "01110", // 5
        "00110" + "01000" + "10000" + "11110" + "10001" + "10001" + "01110", // 6
        "11111" + "00001" + "00010" + "00100" + "01000" + "01000" + "01000", // 7
        "01110" + "10001" + "10001" + "01110" + "10001" + "10001" + "01110", // 8
        "01110" + "10001" + "10001" + "01111" + "00001" + "00010" + "01100", // 9
    };

    private static readonly int[] Pow10 = { 1, 10, 100, 1000 };
}
