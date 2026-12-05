using System.Diagnostics;
using LingFan.Media.Abstractions;
using LingFan.Media.Sources;
using Microsoft.Extensions.DependencyInjection;

namespace PlaybackProbe;

/// <summary>
/// 播放循环：打开、播放、定时采样、停止，可选重复一次以演示后端选择缓存命中。
/// </summary>
/// <remarks>
/// <para>重复打开时先释放旧播放器再从容器取新的——缓存保留在工厂层，
/// 若复用同一实例就测不到「第二次打开直接命中」这条路径。</para>
/// <para>计时用 <see cref="CancellationTokenSource"/> 加超时，不用固定次数的 <c>Task.Delay</c> 累加：
/// 后者会随调度漂移，播 8 秒可能实际跑 9 秒。</para>
/// </remarks>
internal sealed class ProbeRun(IMediaPlayer player, ProbeSinks sinks, ProbeOptions options)
{
    private IMediaPlayer _player = player;

    /// <summary>本次运行是否因后端不支持而提前结束（此时不应再打印验收判定）。</summary>
    public bool Unsupported { get; private set; }

    /// <summary>执行播放循环。</summary>
    /// <param name="services">服务容器（重复打开时从它取新的播放器）。</param>
    /// <returns>进程退出码。</returns>
    public async Task<int> ExecuteAsync(IServiceProvider services)
    {
        int opens = options.Repeat ? 2 : 1;
        for (int n = 1; n <= opens; n++)
        {
            Console.WriteLine($"--- 第 {n} 次 Open（演示{(n == 2 ? "缓存命中" : "首次/回退")}）---");
            try
            {
                await _player.OpenAsync(new FileMediaSource(options.File));
            }
            catch (MediaBackendUnsupportedException ex)
            {
                Console.WriteLine($"[失败] {ex.Message}");
                Unsupported = true;
                return 3;
            }
            Console.WriteLine($"时长={_player.Duration:g} 状态={_player.State}");

            await _player.PlayAsync();
            await SampleUntilElapsedAsync();
            await _player.StopAsync();
            Console.WriteLine($"第 {n} 次结束：视频帧累计={sinks.VideoFrames}, 音频回调={sinks.AudioCallbacks}, 丢帧={_player.VideoDroppedFrames}");

            if (options.Repeat && n == 1)
            {
                await _player.DisposeAsync();   // 释放本次 session；下次 Open 重新建（缓存保留后端选择）
                _player = services.GetRequiredService<IMediaPlayer>();
                // 重新挂事件（Dispose 已解绑）；复用同一处理器，避免两份逻辑走偏（帧路径统计也随之延续）
                sinks.Attach(_player);
                _player.ErrorOccurred += (_, e) => Console.WriteLine($"[错误] {e.Message}");
            }
        }

        await _player.DisposeAsync();
        return 0;
    }

    private async Task SampleUntilElapsedAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(options.Seconds));
        var sw = Stopwatch.StartNew();
        try
        {
            while (!cts.IsCancellationRequested && _player.State == MediaState.Playing)
            {
                await Task.Delay(500, cts.Token);
                Console.WriteLine($"  t={_player.Position:g} 视频帧={sinks.VideoFrames} 音频回调={sinks.AudioCallbacks}");
            }
        }
        catch (OperationCanceledException) { /* 时间到 */ }
        sw.Stop();
    }

    /// <summary>播放器累计丢帧数。</summary>
    public long DroppedFrames => _player.VideoDroppedFrames;
}
