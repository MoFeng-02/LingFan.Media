using System.Diagnostics;
using AwAUI.Imaging;
using AwAUI.UI;
using LingFan.Media.Abstractions;
using LingFan.Media.Sources;
using LingFan.Media.UI.AwAUI;
using Microsoft.Extensions.Logging;
using AwBitmap = AwAUI.Graphics.Bitmap;

namespace LingFan.Media.AwAUITools;

/// <summary>
/// 探针自动化会话：等 AwAUI GPU 互操作就绪 → 打开并播放媒体 → 定时截图 → 停止并记录计数 → 关闭窗口。
/// </summary>
internal sealed class ProbeSession
{
    private readonly ProbeOptions _options;
    private readonly IMediaPlayer _player;
    private readonly ILogger _logger;
    private VideoView? _view;
    private Action? _closeAction;

    /// <summary>
    /// 初始化 <see cref="ProbeSession"/> 的新实例。
    /// </summary>
    /// <param name="options">探针选项。</param>
    /// <param name="player">媒体播放器（由 DI 提供）。</param>
    /// <param name="logger">日志。</param>
    public ProbeSession(ProbeOptions options, IMediaPlayer player, ILogger logger)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _player = player ?? throw new ArgumentNullException(nameof(player));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>由桌面应用在创建主窗口时提供要播放的视图控件。</summary>
    /// <param name="view">视频视图。</param>
    public void AttachView(VideoView view)
    {
        _view = view ?? throw new ArgumentNullException(nameof(view));
    }

    /// <summary>视图挂载后启动自动化播放（后台线程；不阻塞 UI 帧循环）。</summary>
    /// <param name="closeAction">可选的 UI 线程收尾动作（桌面端关闭窗口；iOS 无窗口生命周期时为空）。</param>
    public void Begin(Action? closeAction = null)
    {
        _closeAction = closeAction;
        _ = Task.Run(RunAsync);
    }

    private async Task RunAsync()
    {
        UIHost? host = ProbeRuntime.Host;
        VideoView? view = _view;
        bool playerDisposed = false;
        long start = Stopwatch.GetTimestamp();
        try
        {
            if (host is null)
                throw new InvalidOperationException("AwAUI UIHost 尚未创建，无法启动探针会话。");
            if (view is null)
                throw new InvalidOperationException("VideoView 尚未附加，无法启动探针会话。");

            bool gpuReady = await view.WaitForInteropAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            _logger.LogInformation(
                "[PROBE] start tag={Tag} hardwareAcceleration={Hw} gpuRenderer={Gpu} gpuInteropReady={Ready}",
                _options.ModeTag, _options.HardwareAcceleration, _options.GpuRenderer, gpuReady);

            string media = _options.ResolveMediaPath();
            _logger.LogInformation("[PROBE] media={Media}", media);

            _player.Mode = ProcessingMode.RealTime;
            await _player.OpenAsync(new FileMediaSource(media)).ConfigureAwait(false);
            _logger.LogInformation("[PROBE] opened duration={Duration} state={State}", _player.Duration, _player.State);
            await RunOnUiAsync(host, () =>
            {
                view.Player = _player;
                return true;
            }).ConfigureAwait(false);
            await _player.PlayAsync().ConfigureAwait(false);
            _logger.LogInformation("[PROBE] playing state={State}", _player.State);
            start = Stopwatch.GetTimestamp();

            double duration = _options.DurationSeconds;
            double d1 = Math.Min(3.0, duration * 0.30);
            double d2 = Math.Min(7.0, duration * 0.65);

            bool reached = await WaitUntilAsync(start, d1, stopOnTerminal: true).ConfigureAwait(false);
            if (reached)
                await CaptureAsync(host, "shot-1").ConfigureAwait(false);
            if (reached)
                reached = await WaitUntilAsync(start, Math.Max(d2, d1 + 0.25), stopOnTerminal: true).ConfigureAwait(false);
            if (reached)
                await CaptureAsync(host, "shot-2").ConfigureAwait(false);

            if (reached)
                _ = await WaitUntilAsync(start, duration, stopOnTerminal: true).ConfigureAwait(false);
            await CaptureAsync(host, "final").ConfigureAwait(false);

            _logger.LogInformation(
                "[PROBE] before-stop state={State} elapsed={Elapsed:F2}s",
                _player.State, Stopwatch.GetElapsedTime(start).TotalSeconds);
            await _player.StopAsync().ConfigureAwait(false);
            await DetachPlayerOnUiAsync(host, view).ConfigureAwait(false);
            await _player.DisposeAsync().ConfigureAwait(false);
            playerDisposed = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[PROBE] 自动化会话失败。");
        }
        finally
        {
            if (host is not null && view is not null)
                await DetachPlayerOnUiAsync(host, view).ConfigureAwait(false);

            if (!playerDisposed)
            {
                try
                {
                    await _player.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[PROBE] 播放器释放异常。");
                }
            }

            LogSummary();

            if (host is not null && _closeAction is not null)
            {
                try
                {
                    Action close = _closeAction;
                    await RunOnUiAsync(host, () =>
                    {
                        try
                        {
                            close();
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "[PROBE] 关闭窗口异常。");
                        }

                        return true;
                    }).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[PROBE] 关闭 UI 会话异常。");
                }
            }
        }
    }

    private async Task DetachPlayerOnUiAsync(UIHost host, VideoView view)
    {
        try
        {
            await RunOnUiAsync(host, () =>
            {
                view.Player = null;
                return true;
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[PROBE] 解绑视图播放器异常。");
        }
    }

    private async Task<bool> WaitUntilAsync(long start, double targetSeconds, bool stopOnTerminal)
    {
        while (true)
        {
            if (stopOnTerminal && _player.State is MediaState.Ended or MediaState.Error)
                return false;
            if (Stopwatch.GetElapsedTime(start).TotalSeconds >= targetSeconds)
                return true;
            await Task.Delay(40).ConfigureAwait(false);
        }
    }

    private async Task CaptureAsync(UIHost host, string stage)
    {
        string? directory = _options.ShotDirectory;
        if (string.IsNullOrWhiteSpace(directory))
            return;

        string fullDirectory = Path.GetFullPath(directory);
        Directory.CreateDirectory(fullDirectory);
        string path = Path.Combine(fullDirectory, $"{_options.ModeTag}-{stage}.png");

        CaptureResult result = await RunOnUiAsync(host, () =>
        {
            using AwBitmap? snapshot = host.CaptureSnapshot(1f);
            if (snapshot is null)
                return default;

            byte[] png = PngCodec.Encode(snapshot);
            File.WriteAllBytes(path, png);
            return Analyze(snapshot);
        }).ConfigureAwait(false);

        _logger.LogInformation(
            "[PROBE] capture stage={Stage} ok={Ok} path={Path} size={Width}x{Height} mean={Mean:F1} nonBlack={NonBlack:P1}",
            stage, result.Ok, path, result.Width, result.Height, result.Mean, result.NonBlack);
    }

    private static CaptureResult Analyze(AwBitmap snapshot)
    {
        int width = snapshot.Width;
        int height = snapshot.Height;
        long sum = 0;
        long samples = 0;
        long nonBlack = 0;
        for (int y = 0; y < height; y += 4)
        {
            Span<byte> row = snapshot.GetRow(y);
            for (int x = 0; x < width; x += 4)
            {
                int o = x * 4;
                if (o + 2 >= row.Length)
                    break;
                int luminance = row[o] + row[o + 1] + row[o + 2];
                sum += luminance;
                samples++;
                if (luminance > 24)
                    nonBlack++;
            }
        }

        double mean = samples == 0 ? 0 : sum / (double)samples / 3.0;
        double nonBlackFraction = samples == 0 ? 0 : nonBlack / (double)samples;
        return new CaptureResult(true, width, height, mean, nonBlackFraction);
    }

    private Task<T> RunOnUiAsync<T>(UIHost host, Func<T> action)
    {
        var dispatcher = host.Dispatcher
            ?? throw new InvalidOperationException("AwAUI 桌面宿主没有调度器。");
        if (dispatcher.CheckAccess())
            return Task.FromResult(action());

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        dispatcher.Post(() =>
        {
            try
            {
                tcs.TrySetResult(action());
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }

    private void LogSummary()
    {
        IAwAuiVideoStats? stats = _view?.Stats;
        _logger.LogInformation(
            "[PROBE] SUMMARY tag={Tag} hw={Hw} gpu={Gpu} hardwareFrames={HardwareFrames} " +
            "softwareFrames={SoftwareFrames} hardwareExported={HardwareExported} " +
            "gpuImportedPresented={GpuImportedPresented} bitmapPresented={BitmapPresented} cpuReadbacks={CpuReadbacks} " +
            "skipped={Skipped} dropped={Dropped} pendingDropped={PendingDropped} importFailures={ImportFailures} " +
            "hardwareExportFailures={ExportFailures} bitmapDecodeFailures={BitmapDecodeFailures} contextLost={ContextLost} " +
            "state={State} renderer={Renderer} awauiDegraded={Degraded}",
            _options.ModeTag,
            _options.HardwareAcceleration,
            _options.GpuRenderer,
            stats?.HardwareFramesSeen ?? 0,
            stats?.SoftwareFramesSeen ?? 0,
            stats?.HardwareExported ?? 0,
            stats?.GpuImportedPresented ?? 0,
            stats?.BitmapPresented ?? 0,
            stats?.CpuReadbackFrames ?? 0,
            stats?.SkippedFrames ?? 0,
            stats?.DroppedFrames ?? 0,
            stats?.PendingDroppedFrames ?? 0,
            stats?.ImportFailures ?? 0,
            stats?.HardwareExportFailures ?? 0,
            stats?.BitmapDecodeFailures ?? 0,
            stats?.ContextLostCount ?? 0,
            _player.State,
            ProbeRuntime.RendererName ?? "?",
            Interlocked.Read(ref ProbeRuntime.DegradedCount));
    }

    private readonly record struct CaptureResult(
        bool Ok, int Width, int Height, double Mean, double NonBlack);
}
