using AwAUI.UI;
using LingFan.Media.UI.AwAUI;
using UiText = AwAUI.UI.Text;

namespace LingFan.Media.AwAUITools;

/// <summary>
/// 演示页面：标题、<see cref="VideoView"/> 播放区与实时计数行。
/// </summary>
internal sealed class VideoPage : Component
{
    private const string StyleSheet = """
        .page {
            width: 100%;
            height: 100%;
            padding: 34px 22px 18px 22px;
            display: flex;
            flex-direction: column;
            gap: 10px;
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
            border-radius: 20px;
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
        """;

    private const string MobileStyleSheet = """
        .page {
            width: 100%;
            height: 100%;
            padding: 52px 16px 18px 16px;
            display: flex;
            flex-direction: column;
            gap: 10px;
            background-color: #0b1220;
            color: #f8fafc;
        }
        .title {
            font-size: 22px;
            font-weight: 700;
            color: #38bdf8;
        }
        .subtitle {
            font-size: 12px;
            color: #94a3b8;
        }
        .player {
            width: 100%;
            height: 420px;
            border-radius: 16px;
            background-color: #000000;
            object-fit: contain;
        }
        .footer {
            font-size: 12px;
            color: #cbd5e1;
        }
        .hint {
            font-size: 11px;
            color: #64748b;
        }
        """;

    private readonly VideoView _view;
    private readonly ProbeOptions _options;
    private readonly State<long> _tick = new(0);

    /// <summary>
    /// 初始化 <see cref="VideoPage"/> 的新实例。
    /// </summary>
    /// <param name="view">AwAUI 视频视图（其内部视口使用 CSS 类 <c>player</c>）。</param>
    /// <param name="options">探针选项（决定页面副标题与提示）。</param>
    public VideoPage(VideoView view, ProbeOptions options)
    {
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _view.AfterRenderTick += OnAfterRenderTick;
    }

    /// <inheritdoc/>
    protected override string GlobalStyleSheet =>
        OperatingSystem.IsIOS() || OperatingSystem.IsAndroid() ? MobileStyleSheet : StyleSheet;

    /// <inheritdoc/>
    protected override Node Build()
    {
        string tag = _options.ModeTag;
        bool windows = OperatingSystem.IsWindows();
        bool android = OperatingSystem.IsAndroid();
        bool linux = OperatingSystem.IsLinux();
        string platform = windows ? "Windows" : android ? "Android" : linux ? "Linux" : OperatingSystem.IsIOS() ? "iOS" : "macOS";
        string subtitle = _options switch
        {
            { HardwareAcceleration: true, GpuRenderer: true } when windows =>
                $"Windows · FFmpeg D3D11VA → D3D11 VideoProcessor → DXGI NT 共享纹理 → AwAUI GpuViewport ({tag})",
            { HardwareAcceleration: true, GpuRenderer: true } when android =>
                $"Android · MediaCodec 硬解 → GLES AHardwareBuffer 零拷贝 → AwAUI GpuViewport ({tag})",
            { HardwareAcceleration: true, GpuRenderer: true } when linux =>
                $"Linux · FFmpeg VAAPI 硬解 → Vulkan 共享表面 Opaque FD → AwAUI Vulkan 零拷贝 → GpuViewport ({tag})",
            { HardwareAcceleration: true, GpuRenderer: true } =>
                $"{platform} · Apple VideoToolbox → Metal 着色输出 BGRA IOSurface → AwAUI GpuViewport ({tag})",
            { HardwareAcceleration: false, GpuRenderer: true } when windows =>
                $"Windows · FFmpeg 软件解码 → CPU 位图回退 → AwAUI GpuViewport ({tag})",
            { HardwareAcceleration: false, GpuRenderer: true } when android =>
                $"Android · MediaCodec 软件解码 → CPU 位图回退 → AwAUI GpuViewport ({tag})",
            { HardwareAcceleration: false, GpuRenderer: true } when linux =>
                $"Linux · FFmpeg 软件解码 → CPU 位图回退 → AwAUI Vulkan GpuViewport ({tag})",
            { HardwareAcceleration: false, GpuRenderer: true } =>
                $"{platform} · 软件解码 → CPU 位图回退 → AwAUI GpuViewport ({tag})",
            { HardwareAcceleration: true, GpuRenderer: false } when windows =>
                $"Windows · FFmpeg D3D11VA → CPU 回读 → AwAUI 软件光栅 ({tag})",
            { HardwareAcceleration: true, GpuRenderer: false } when android =>
                $"Android · MediaCodec 零拷贝 → AwAUI 软件光栅（AHB 无法导入）({tag})",
            { HardwareAcceleration: true, GpuRenderer: false } when linux =>
                $"Linux · FFmpeg VAAPI 零拷贝 → AwAUI 软件光栅（Vulkan 纹理无法导入）({tag})",
            { HardwareAcceleration: true, GpuRenderer: false } =>
                $"{platform} · Apple VideoToolbox → CPU 回读 → AwAUI 软件光栅 ({tag})",
            _ when windows =>
                $"Windows · FFmpeg 软件解码 → CPU 位图回退 → AwAUI 软件光栅 ({tag})",
            _ =>
                $"{platform} · 软件解码 → CPU 位图回退 → AwAUI 软件光栅 ({tag})",
        };

        var footer = UiText.Bind(() =>
        {
            IAwAuiVideoStats? stats = _view.Stats;
            return $"GPU 导入 {stats?.GpuImportedPresented ?? 0} 帧 · 位图 {stats?.BitmapPresented ?? 0} 帧 · " +
                $"CPU 回读 {stats?.CpuReadbackFrames ?? 0} · 跳过 {stats?.SkippedFrames ?? 0} · tick {_tick.Value}";
        });
        footer.Class = "footer";

        var decoded = UiText.Bind(() =>
        {
            IAwAuiVideoStats? stats = _view.Stats;
            return $"输入：硬解 {stats?.HardwareFramesSeen ?? 0} / 软解 {stats?.SoftwareFramesSeen ?? 0} · " +
                $"丢弃 {stats?.DroppedFrames ?? 0} · 导入失败 {stats?.ImportFailures ?? 0} · tick {_tick.Value}";
        });
        decoded.Class = "hint";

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
                        new UiText(subtitle) { Class = "subtitle" },
                    },
                },
                _view,
                footer,
                decoded,
                new UiText(windows
                    ? "硬解路径：ImportTexture(DXGI NT) → GpuSurface.Present(keyed mutex)；软件帧：PresentSoftwareFallback(Bitmap)"
                    : android
                        ? "硬解路径：AHB → ImportTexture(HardwareBuffer) → GpuSurface.Present；软件帧：PresentSoftwareFallback(Bitmap)"
                        : linux
                            ? "硬解路径：共享表面 Opaque FD → ImportTexture → GpuSurface.Present（设备空闲交接）；软件帧：PresentSoftwareFallback(Bitmap)"
                            : "硬解路径：Metal 输出 BGRA IOSurface → ImportTexture(IOSurface) → GpuSurface.Present；软件帧：PresentSoftwareFallback(Bitmap)") { Class = "hint" },
            },
        };
    }

    private void OnAfterRenderTick()
    {
        _tick.Value = _tick.Peek() + 1;
    }
}
