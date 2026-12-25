using System;
using System.Collections.Generic;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Core;

/// <summary>
/// <see cref="IFrameChannel"/> 的线程安全多播实现。订阅者先快照再派发，允许派发期间安全增删订阅；
/// 订阅稳定后快照数组复用，每次投递为每个订阅者创建独立的元数据借用壳。
/// </summary>
/// <remarks>
/// 设计约束：管线在 <see cref="Emit"/> 返回后归还源帧。通道为每个 Sink 分发独立借用壳并在回调后释放该壳：
/// CPU 软件资源包装为独立像素副本（<see cref="ISoftwareFrameResource"/>），GPU 资源仅零拷贝借用、不增减引用。
/// Sink 不得跨回调保留借用壳，也不得释放借用壳内的资源；跨回调持有须显式调用 TryCopy（可共享资源亦可 TryClone）。
/// </remarks>
internal sealed class FrameChannel : IFrameChannel
{
    private readonly List<IFrameSink> _sinks = new();
    private IFrameSink[] _snapshot = [];
    private bool _snapshotDirty = true;
    private readonly object _gate = new();

    public IDisposable Subscribe(IFrameSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        lock (_gate)
        {
            _sinks.Add(sink);
            _snapshotDirty = true;
        }
        return new Subscription(this, sink);
    }

    public void Emit(VideoFrame frame)
    {
        IFrameSink[] snapshot;
        lock (_gate)
        {
            if (_snapshotDirty)
            {
                _snapshot = _sinks.ToArray();
                _snapshotDirty = false;
            }
            snapshot = _snapshot;
        }
        foreach (var sink in snapshot)
        {
            var borrowed = frame.CreateBorrowedView();
            try { sink.OnFrame(borrowed); }
            finally { borrowed.Dispose(); }
        }
    }

    public void Unsubscribe(IFrameSink sink)
    {
        lock (_gate)
        {
            if (_sinks.Remove(sink))
                _snapshotDirty = true;
        }
    }

    private sealed class Subscription : IDisposable
    {
        private readonly FrameChannel _owner;
        private readonly IFrameSink _sink;
        private bool _disposed;

        public Subscription(FrameChannel owner, IFrameSink sink)
        {
            _owner = owner;
            _sink = sink;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _owner.Unsubscribe(_sink);
        }
    }
}
