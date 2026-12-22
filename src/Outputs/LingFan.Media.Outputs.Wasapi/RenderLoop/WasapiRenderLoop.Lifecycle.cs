using System.Collections.Concurrent;
using System.Buffers;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.Versioning;

namespace LingFan.Media.Outputs.Wasapi;

// WasapiRenderLoop 的 生命周期（Dispose/DisposeAsync：Shutdown 投递与 COM 释放等待） 职责段（部分类，由 WasapiRenderLoop.cs 按职责拆分，编译期等价）。
// 线程模型/字段/ctor/属性在主文件。
internal sealed partial class WasapiRenderLoop
{
    /// <inheritdoc cref="WasapiOutput.Dispose"/>
    public void Dispose()
    {
        lock (_disposeSync)
        {
            RenderItem? shutdown = null;
            Thread? thread = null;
            lock (_enqueueGate)
            {
                if (_disposed) return;
                _disposed = true;
                // 先置位关闭信号：渲染线程在 WriteFrame 的缓冲满丢帧路径不阻塞。
                _shutdownEvent.Set();
                if (_thread is not null)
                {
                    thread = _thread;
                    // Shutdown 与提交共用生命周期锁：入队后不会再有新工作项排到它后面。
                    shutdown = new RenderItem(ItemKind.Shutdown, null);
                    _queue.Enqueue(shutdown);
                    _workAvailable.Set();
                }
            }

            if (shutdown is not null)
            {
                // 线程若已在 Shutdown 入队前异常退出，finally 已完成队列清理；这里补做一次清理，
                // 避免等待一个不会再被消费的 Shutdown 项。
                if (_renderThreadExited)
                    DrainPendingItems();

                try { shutdown.Done.Wait(); } catch { /* 释放时忽略错误 */ }
                if (thread is not null)
                {
                    try { thread.Join(); } catch { /* 释放时忽略错误 */ }
                }
            }
            else
            {
                // 极端情况：STA 线程从未创建（InitializeAsync 未被调用），直接释放 COM 对象；
                // 回收已投递工作项的快照缓冲并放行等待方（无消费者时不得让调用方挂死或缓冲泄漏）。
                ReleaseComObjects();
            }

            // 清理线程退出前未消费的队列残余并放行等待方（正常路径应为空，异常退出/无消费者路径由此收口）。
            DrainPendingItems();

            // 释放事件句柄：生命周期锁保证已无提交方在 Set，渲染线程已退出或从未创建。
            lock (_enqueueGate)
            {
                _thread = null;
                if (_bufferEvent != null)
                {
                    _bufferEvent.Dispose();
                    _bufferEvent = null;
                }
                _workAvailable.Dispose();
                _shutdownEvent.Dispose();
            }

            // STA 公寓（CoInitializeEx(COINIT_APARTMENTTHREADED)）由渲染线程在 Shutdown 消息处理完成后
            // 经 RenderThreadProc finally -> CoUninitialize 正确反初始化，避免 COM 单元状态跨实例泄漏。

            if (_submittedFrames > 0 || _droppedFrames > 0)
            {
                double approxSec = _sampleRate > 0 ? (double)_submittedSamples / _sampleRate : 0.0;
                _logger.LogWarning(
                    "[WASAPI-DIAG] submittedFrames={SubmittedFrames} submittedSamples={SubmittedSamples} approxSeconds={ApproxSeconds:F2} droppedFrames={DroppedFrames} bufferSize={BufferSize} sampleRate={SampleRate}",
                    _submittedFrames, _submittedSamples, approxSec, _droppedFrames, _bufferSize, _sampleRate);
                // 双输出：ILogger 未接入可见输出通道时，用 Console 兜底确保诊断信息可见
                Console.WriteLine($"[WASAPI-DIAG] submittedFrames={_submittedFrames} submittedSamples={_submittedSamples} approxSeconds={approxSec:F2} droppedFrames={_droppedFrames} bufferSize={_bufferSize} sampleRate={_sampleRate}");
            }

            _initialized = false;
            _logger.LogDebug("WASAPI 渲染线程已释放");
        }
    }

    /// <inheritdoc cref="WasapiOutput.DisposeAsync"/>
    /// <remarks>
    /// 接口契约：COM 释放为快速同步调用，无 I/O 可 await。
    /// 委托 <see cref="Dispose"/> + 返回 <see cref="ValueTask.CompletedTask"/>，非伪异步。
    /// </remarks>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// 清理队列中未被消费的工作项：归还租借的 PCM 缓冲并唤醒等待方。
    /// 可由 Dispose 或渲染线程退出路径调用；ConcurrentQueue 的原子出队保证同一项只被清理一次。
    /// </summary>
    private void DrainPendingItems()
    {
        while (_queue.TryDequeue(out var item))
        {
            // 已取消的帧按正常取消收尾，不把取消当失败上报；其余未消费项以关闭异常唤醒等待方。
            if (item.Exception is null
                && !(item.Kind == ItemKind.Frame && item.Cancellation.IsCancellationRequested))
            {
                item.Exception = new ObjectDisposedException(GetType().FullName);
            }
            item.ReturnPcmBuffer();
            item.Done.Set();
        }
    }

    internal enum ItemKind : byte { Control, Frame, Shutdown }

    /// <summary>
    /// 渲染线程工作项：控制消息（Action/Func）或音频帧快照（Frame）或关闭（Shutdown）。
    /// 调用方 Enqueue + Set(_workAvailable) 唤醒渲染线程；渲染线程处理完后 Set(Done) 通知调用方。
    /// </summary>
    /// <remarks>
    /// Frame 项携带提交时刻的 PCM 快照（<see cref="PcmBuffer"/> 为 ArrayPool 租借，渲染线程处理完单点归还）：
    /// 调用方取消等待后原帧可能立即归池复用，渲染线程只读快照，绝不触碰原帧。
    /// <see cref="Cancellation"/> 为调用方令牌：已取消的帧不再写入设备（旧位置音频不外泄）。
    /// </remarks>
    internal sealed class RenderItem
    {
        public readonly ItemKind Kind;
        public readonly AudioFrame? Frame;
        public readonly byte[]? PcmBuffer;
        public readonly ArrayPool<byte>? PcmPool;
        public readonly CancellationToken Cancellation;
        public Action? Action;
        public Func<object?>? Func;
        public object? Result;
        public Exception? Exception;
        public readonly ManualResetEventSlim Done = new(false);
        private int _pcmReturned;

        public RenderItem(ItemKind kind, AudioFrame? frame, byte[]? pcmBuffer = null, CancellationToken ct = default, ArrayPool<byte>? pcmPool = null)
        {
            Kind = kind;
            Frame = frame;
            PcmBuffer = pcmBuffer;
            PcmPool = pcmPool;
            Cancellation = ct;
        }

        /// <summary>归还本项租借的 PCM 快照缓冲（若存在），重复调用只归还一次。</summary>
        public void ReturnPcmBuffer()
        {
            byte[]? buffer = PcmBuffer;
            if (buffer is null || Interlocked.Exchange(ref _pcmReturned, 1) != 0)
                return;
            (PcmPool ?? ArrayPool<byte>.Shared).Return(buffer);
        }

        public void Invoke()
        {
            if (Action is not null) Action();
            else Result = Func!();
        }
    }
}
