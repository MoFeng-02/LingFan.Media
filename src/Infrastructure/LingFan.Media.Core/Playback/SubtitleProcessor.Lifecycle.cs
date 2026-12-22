using Microsoft.Extensions.Logging;

namespace LingFan.Media.Core;

// SubtitleProcessor 的 生命周期（Dispose/EnsureThreadStopped/DisposeAsync） 职责段（部分类，由 SubtitleProcessor.cs 按职责拆分，编译期等价）。
// 字段/ctor 与对外控制面（Start/Pause/Stop/Clear）在主文件。
public sealed partial class SubtitleProcessor
{
    /// <summary>
    /// 释放处理组件资源（解码锁和 CTS）。
    /// </summary>
    /// <remarks>
    /// <para>必须在处理线程退出后调用。DisposeAsync 路径在 Step_StopPipelinesAsync join 后调用。</para>
    /// </remarks>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        // 释放信号量前确保处理线程已退出，避免 SemaphoreSlim.Dispose 与并发 WaitAsync/Release 的未定义行为
        EnsureThreadStopped();

        if (IsQuiescent)
        {
            _decodeLock.Dispose();
            _cts.Dispose();
        }
        else
        {
            // join 超时：处理线程可能仍在解码锁/令牌上操作，释放会与在途调用竞态；有意保留。
            _logger.LogWarning("字幕处理线程 join 超时，有意保留解码锁与 CTS 不释放，避免与在途操作竞态");
        }
    }

    /// <summary>
    /// 释放解码锁前停止并 join 处理线程。
    /// 仅当当前不在处理线程自身上调用时才等待，避免自死锁。
    /// 正常流程（MediaPlayer 已先 join）下任务已完成，Wait 立即返回，无阻塞。
    /// </summary>
    private void EnsureThreadStopped()
    {
        if (_processTask is null)
            return;
        if (Task.CurrentId == _processTask.Id)
            return; // 防御：若在处理线程自身上调用则不等待（理论上不会发生）

        _isRunning = false;
        _isPaused = false;
        _cts.Cancel();
        try
        {
            _processTask.Wait(TimeSpan.FromSeconds(5));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "字幕处理线程 join 失败，仍继续释放资源");
        }
    }

    /// <summary>
    /// 异步释放处理组件资源。优先使用（MediaPlayer.DisposeAsync 在线程 join 后调用）。
    /// </summary>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
