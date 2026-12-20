using System;
using System.Collections.Concurrent;

namespace LingFan.Media.Core;

/// <summary>
/// 帧对象池。复用帧实例减少 GC 压力。
/// </summary>
/// <remarks>
/// <para>线程安全：使用 <see cref="ConcurrentStack{T}"/> 天然线程安全。</para>
/// <para>生命周期：Session 级（每个 <see cref="MediaPlayer"/> 拥有独立池）。</para>
/// <para>工作流程：</para>
/// <list type="number">
/// <item><see cref="Rent"/>：从池中弹出一个帧壳（或通过工厂创建新壳）</item>
/// <item>解码器调用 <c>VideoFrame.Reset(...)</c> 填充帧数据</item>
/// <item>管线消费帧（Present/Submit）</item>
/// <item><see cref="Return"/>：重置帧状态（释放 Resource）后推回池中</item>
/// </list>
/// <para><b>异步策略</b>：sync（纯内存操作，无 I/O）。<see cref="Rent"/> 和 <see cref="Return"/> 均为同步。</para>
/// <para><b>AOT 兼容</b>：sealed 类，泛型 + ConcurrentStack，无反射。</para>
/// </remarks>
/// <typeparam name="T">帧类型（VideoFrame / AudioFrame）。</typeparam>
public sealed class FramePool<T> : IFramePool<T>, IDisposable where T : class
{
    private readonly ConcurrentStack<T> _pool = new();
    private readonly Func<T> _factory;
    private readonly Action<T>? _reset;
    private readonly int _maxSize;
    private bool _disposed;

    /// <summary>
    /// 初始化 <see cref="FramePool{T}"/> 的新实例。
    /// </summary>
    /// <param name="factory">创建新帧的工厂（池为空时调用）。</param>
    /// <param name="reset">重置帧状态的回调（Return 时调用，释放 Resource 等）。可为 null。</param>
    /// <param name="maxSize">最大池大小，防内存泄漏（默认 16）。</param>
    public FramePool(Func<T> factory, Action<T>? reset = null, int maxSize = 16)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _reset = reset;
        _maxSize = maxSize > 0 ? maxSize : 16;
    }

    /// <summary>
    /// 租用一个帧实例。池中有可用帧时弹出，否则通过工厂创建。
    /// </summary>
    /// <returns>帧实例（需调用方通过 Reset 填充数据）。</returns>
    public T Rent()
    {
        if (_pool.TryPop(out var frame))
            return frame;
        return _factory();
    }

    /// <summary>
    /// 归还帧实例到池中。池满时 Dispose 帧而非入池。
    /// </summary>
    /// <param name="frame">要归还的帧。</param>
    public void Return(T frame)
    {
        ArgumentNullException.ThrowIfNull(frame);

        // 交叠挂起：资源仍被共享（计数>1）时不立即复用壳——先还创建者那份，
        // 壳等待最后一份引用释放后续体归还（Return 重入，此时计数 0 走正常入池）。
        // 对任意可共享资源成立（CPU 软帧与 GPU 零拷贝帧如 AHardwareBuffer 同等对待），
        // 否则 GPU 帧在被下游 Retain/Clone 持有期间会被提前重置复用，造成数据串帧。
        if (frame is VideoFrame vf && vf.Resource is IShareableFrameResource sr && sr.RefCount > 1)
        {
            System.Threading.Interlocked.Increment(ref _retSuspendBranch);
            sr.SetLastReleaseCallback(() => Return(frame));
            sr.Release();
            return;
        }

        if (System.Threading.Volatile.Read(ref _disposed))
        {
            System.Threading.Interlocked.Increment(ref _retDisposedBranch);
            if (frame is IDisposable d) d.Dispose();
            return;
        }

        if (_pool.Count >= _maxSize)
        {
            // 池满，释放帧
            System.Threading.Interlocked.Increment(ref _retFullBranch);
            if (frame is IDisposable d) d.Dispose();
            return;
        }

        System.Threading.Interlocked.Increment(ref _retEnqueueBranch);
        _reset?.Invoke(frame);
        _pool.Push(frame);

        // Dispose 可能在「disposed 检查」与「入池」之间完成排空：入池后复检处置标记，
        // 已处置则排空池（含本帧）。否则本帧会遗留在已处置的池中永不释放。
        // reset 回调可能释放 GPU 资源（耗时/有锁序），不在锁内执行，故用复检而非互斥锁闭合竞态。
        if (System.Threading.Volatile.Read(ref _disposed))
        {
            while (_pool.TryPop(out var leftover))
            {
                if (leftover is IDisposable d) d.Dispose();
            }
        }
    }

    // 泄漏对账：三分支命中计数（disposed/满池/入池）+ 交叠挂起计数。
    internal static long _retDisposedBranch, _retFullBranch, _retEnqueueBranch, _retSuspendBranch;

    /// <summary>
    /// 释放池中所有帧。池 Dispose 后 Return 的帧也会被 Dispose。
    /// </summary>
    public void Dispose()
    {
        if (System.Threading.Volatile.Read(ref _disposed)) return;
        System.Threading.Volatile.Write(ref _disposed, true);

        while (_pool.TryPop(out var frame))
        {
            if (frame is IDisposable d) d.Dispose();
        }
    }
}
