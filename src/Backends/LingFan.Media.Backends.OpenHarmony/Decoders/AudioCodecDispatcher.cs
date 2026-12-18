using System.Collections.Concurrent;

namespace LingFan.Media.Backends.OpenHarmony.Decoders;

/// <summary>
/// 音频解码器专用单线程调度器（线程桥）。OHOS 音频同步模式的 Query/Push/Free 须钉在
/// 固定线程（官方示例用专用工作线程；跨线程池线程调用 Query 返回 InvalidVal）。
/// 所有原生调用经本调度器串行化到同一线程，调用方同步取结果（同步交接是唯一形态）。
/// </summary>
/// <remarks>
/// AOT 兼容：BlockingCollection + 专用 Thread，无反射。Dispose 停止线程并排空队列。
/// </remarks>
internal sealed class AudioCodecDispatcher : IDisposable
{
    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _thread;
    private bool _disposed;

    /// <summary>启动专用调度线程。</summary>
    /// <param name="name">线程名（诊断用）。</param>
    public AudioCodecDispatcher(string name)
    {
        _thread = new Thread(RunLoop) { IsBackground = true, Name = name };
        _thread.Start();
    }

    private void RunLoop()
    {
        foreach (var action in _queue.GetConsumingEnumerable())
        {
            try { action(); }
            catch (Exception) { /* 工作项异常已在调用侧捕获并转结果，此处兜底防线程退出 */ }
        }
    }

    /// <summary>把无返回工作项钉到调度线程执行并同步等待完成。</summary>
    /// <param name="action">工作项。</param>
    public void Invoke(Action action)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var done = new ManualResetEventSlim(false);
        Exception? error = null;
        _queue.Add(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
            finally { done.Set(); }
        });
        done.Wait();
        if (error is not null) throw error;
    }

    /// <summary>把有返回工作项钉到调度线程执行并同步取结果。</summary>
    /// <typeparam name="T">结果类型。</typeparam>
    /// <param name="func">工作项。</param>
    /// <returns>工作项返回值。</returns>
    public T Invoke<T>(Func<T> func)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var done = new ManualResetEventSlim(false);
        T result = default!;
        Exception? error = null;
        _queue.Add(() =>
        {
            try { result = func(); }
            catch (Exception ex) { error = ex; }
            finally { done.Set(); }
        });
        done.Wait();
        if (error is not null) throw error;
        return result;
    }

    /// <summary>停止调度线程（排空队列后退出）。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _queue.CompleteAdding();
        _thread.Join(TimeSpan.FromSeconds(5));
        _queue.Dispose();
    }
}