using System;
using AwAUI.Css;
using AwAUI.UI;
using LingFan.Media.UI.AwAUI;
using UiText = AwAUI.UI.Text;

namespace LingFan.Media.AwAUIProbe;

/// <summary>
/// AwAUI 探针页面：以 <see cref="GpuViewport"/> 承载 LingFan 视频帧的软件位图呈现。
/// </summary>
public sealed class VideoPage : Component
{
    private readonly AwAuiVideoPresenter _presenter;

    /// <summary>
    /// 初始化 <see cref="VideoPage"/> 的新实例。
    /// </summary>
    /// <param name="presenter">视频帧呈现器（其 <see cref="AwAuiVideoPresenter.Surface"/> 绑定到视口）。</param>
    public VideoPage(AwAuiVideoPresenter presenter)
    {
        _presenter = presenter ?? throw new ArgumentNullException(nameof(presenter));
    }

    /// <summary>探针页面样式表。</summary>
    public static StyleSheet Styles { get; } = StyleSheet.Parse("""
        .page {
            width: 100%;
            height: 100%;
            padding: 48px 20px 24px 20px;
            display: flex;
            flex-direction: column;
            gap: 14px;
            background-color: #0b1220;
            color: #f8fafc;
        }
        .title {
            font-size: 24px;
            font-weight: 700;
            color: #38bdf8;
        }
        .subtitle {
            font-size: 13px;
            color: #94a3b8;
        }
        .player {
            width: 100%;
            height: 560px;
            border-radius: 24px;
            background-color: #000000;
            object-fit: contain;
        }
        .footer {
            font-size: 13px;
            color: #cbd5e1;
        }
        .hint {
            font-size: 12px;
            color: #64748b;
        }
        """);

    /// <inheritdoc/>
    protected override Node Build()
    {
        return new Div
        {
            Class = "page",
            Children =
            {
                new Div
                {
                    Children =
                    {
                        new UiText("LingFan.Media × AwAUI") { Class = "title" },
                        new UiText("OpenHarmony · AVCodec / AVDemuxer · OHAudio · GpuViewport") { Class = "subtitle" },
                    },
                },
                new GpuViewport
                {
                    Surface = _presenter.Surface,
                    ContinuousRendering = true,
                    OnRenderTick = _presenter.OnRenderTick,
                    Class = "player",
                },
                new UiText("帧源：OpenHarmony AVCodec 软件解码 → AwAUI Bitmap") { Class = "footer" },
                new UiText("CPU 回退：NV12 → RGBA → GpuSurface.PresentSoftwareFallback") { Class = "hint" },
            },
        };
    }
}
