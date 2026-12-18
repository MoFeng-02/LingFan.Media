using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.HarmonyOS;
using AwAUI.HarmonyOS.Interop;
using AwAUI.Platform;
using AwAUI.Rhi.Gles;
using AwAUI.Text;
using AwAUI.UI;
using LingFan.Media.UI.AwAUI;

namespace LingFan.Media.AwAUIProbe;

/// <summary>
/// HarmonyOS NEXT NativeAOT 入口：导出 C ABI <c>awaui_ohos_app_init</c>，
/// 在 <c>XComponent</c> 首次创建 Surface 时初始化 <see cref="OhosPlatform"/>、
/// <see cref="GlesRenderer"/>、<see cref="SystemFonts.Default"/> 与 <see cref="AwApp.CreateHost"/>，
/// 随后启动 LingFan 播放并把视频帧经 <see cref="AwAuiVideoPresenter"/> 交给 AwAUI 视口呈现。
/// </summary>
public static unsafe class AppEntry
{
    static OhosPlatform? s_platform;
    static RenderBackend? s_renderer;
    static UIHost? s_host;
    static AwAuiVideoPresenter? s_presenter;

    sealed class NativeWakeupHostBridge : OhosHostBridge
    {
        readonly delegate* unmanaged[Cdecl]<void> _wakeup;

        public NativeWakeupHostBridge(delegate* unmanaged[Cdecl]<void> wakeup) => _wakeup = wakeup;

        // 连续视频帧会高频请求重绘：AwAUI 默认的 OH_DisplaySoloist 帧钟在回调线程停止与
        // 主线程启动并发时存在锁顺序反转；改由宿主主循环异步投递帧节拍（PreferHostVSync）。
        public override bool PreferHostVSync => true;

        public override void RequestVSync()
        {
            var platform = s_platform;
            if (platform is null)
                return;
            // 异步入队到宿主主循环，避免在 UIHost 渲染帧内同步回调造成无限重入。
            platform.Dispatcher.Post(static () =>
            {
                long timestampNs = (long)(Stopwatch.GetTimestamp() * (1_000_000_000.0 / Stopwatch.Frequency));
                s_platform?.CurrentWindow?.NotifyVSync(timestampNs);
            });
        }

        public override void RequestWakeup()
        {
            if (_wakeup != null) _wakeup();
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_app_init", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int Init(
        int width,
        int height,
        double density,
        delegate* unmanaged[Cdecl]<void> wakeupCallback)
    {
        try
        {
            Teardown();

            OhosHostBridge hostBridge = new NativeWakeupHostBridge(wakeupCallback);

            var platform = new OhosPlatform(hostBridge, width, height, density);
            OhosNativeHost.Attach(platform);
            s_platform = platform;

            RenderBackend renderer = GlesRenderer.Create(preferGpu: true);
            var fonts = new FontCollection { SystemFonts = SystemFonts.Default };
            var textEngine = new DefaultTextEngine(fonts);

            var options = new WindowOptions
            {
                Title = "AwAUI Probe",
            };

            var presenter = new AwAuiVideoPresenter();
            var root = new VideoPage(presenter);
            UIHost host = AwApp.CreateHost(platform, options, renderer, textEngine, root, VideoPage.Styles);
            host.ClearColor = new Color(11, 18, 32, 255);
            host.RequestFrame();

            s_renderer = renderer;
            s_host = host;
            s_presenter = presenter;

            LingFanPlayback.Start(presenter);
            return 0;
        }
        catch
        {
            Teardown();
            return -1;
        }
    }

    static void Teardown()
    {
        if (s_host is not null)
        {
            s_host.Dispose();
            s_host = null;
        }

        if (s_presenter is not null)
        {
            s_presenter.Dispose();
            s_presenter = null;
        }

        if (s_renderer is not null)
        {
            s_renderer.Dispose();
            s_renderer = null;
        }

        if (s_platform is not null)
        {
            OhosNativeHost.Detach(s_platform);
            s_platform.Dispose();
            s_platform = null;
        }
    }
}
