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
        if (_disposed) return;
        _disposed = true;

        // 向渲染线程投递 Shutdown 消息：触发 COM 释放（ReleaseComObjects）+ CoUninitialize，并停止线程。
        if (_thread is not null)
        {
            try
            {
                // 先置位关闭信号：渲染线程在 WriteFrame 的缓冲满丢帧路径不阻塞；Shutdown 消息入队后
                // 渲染线程得以快速处理完队列并进入 Shutdown，避免退出时长时间等待。
                _shutdownEvent.Set();
                var shutdown = new RenderItem(ItemKind.Shutdown, null);
                _queue.Enqueue(shutdown);
                _workAvailable.Set();
                shutdown.Done.Wait();   // 等到渲染线程完成 COM 释放
            }
            catch { /* 释放时忽略错误 */ }

            try { _thread.Join(); } catch { }
            _thread = null;
        }
        else
        {
            // 极端情况：STA 线程从未创建（InitializeAsync 未被调用），直接释放 COM 对象；
            // 回收已投递工作项的快照缓冲并放行等待方（无消费者时不得让调用方挂死或缓冲泄漏）。
            ReleaseComObjects();
            while (_queue.TryDequeue(out var orphan))
            {
                if (orphan.PcmBuffer is not null)
                    ArrayPool<byte>.Shared.Return(orphan.PcmBuffer);
                orphan.Done.Set();
            }
        }

        // 释放事件句柄
        if (_bufferEvent != null)
        {
            _bufferEvent.Dispose();
            _bufferEvent = null;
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
        public readonly CancellationToken Cancellation;
        public Action? Action;
        public Func<object?>? Func;
        public object? Result;
        public Exception? Exception;
        public readonly ManualResetEventSlim Done = new(false);

        public RenderItem(ItemKind kind, AudioFrame? frame, byte[]? pcmBuffer = null, CancellationToken ct = default)
        {
            Kind = kind;
            Frame = frame;
            PcmBuffer = pcmBuffer;
            Cancellation = ct;
        }

        public void Invoke()
        {
            if (Action is not null) Action();
            else Result = Func!();
        }
    }
}
