namespace LingFan.Media.Renderers.Shared;

/// <summary>按引用计数延迟销毁 GPU 设备、命令队列或上下文等共享资源。</summary>
/// <remarks>
/// 工厂、帧生产者与存活帧各持有一份租约。只有最后一份租约释放后，
/// 销毁回调才执行，同一互斥锁隔离正在进行的原生调用。
/// </remarks>
public sealed class SharedResourceLifetime
{
    private readonly Action _release;
    private int _references = 1;

    /// <summary>创建共享资源租约。</summary>
    /// <param name="release">最后一份租约释放时执行一次的底层销毁回调。</param>
    /// <exception cref="ArgumentNullException"><paramref name="release"/> 为 null。</exception>
    public SharedResourceLifetime(Action release)
    {
        ArgumentNullException.ThrowIfNull(release);
        _release = release;
    }

    /// <summary>取得可用于串行化原生调用与最终销毁的锁。</summary>
    public object SyncRoot { get; } = new();

    /// <summary>增加一份租约；共享资源已经销毁时返回 false。</summary>
    /// <returns>成功增加租约时返回 true。</returns>
    public bool TryRetain()
    {
        lock (SyncRoot)
        {
            if (_references <= 0) return false;
            checked { _references++; }
            return true;
        }
    }

    /// <summary>增加一份租约，已经销毁时抛出异常。</summary>
    /// <exception cref="ObjectDisposedException">共享资源已经销毁。</exception>
    public void Retain()
    {
        if (!TryRetain())
            throw new ObjectDisposedException(nameof(SharedResourceLifetime));
    }

    /// <summary>释放一份租约，最后一份释放后执行底层销毁回调。</summary>
    /// <remarks>销毁回调在 <see cref="SyncRoot"/> 内执行，以隔离使用同一锁的原生调用。</remarks>
    public void Release()
    {
        lock (SyncRoot)
        {
            if (_references <= 0) return;
            if (--_references == 0) _release();
        }
    }

    /// <summary>在资源仍存活且持有互斥锁时执行原生操作。</summary>
    /// <typeparam name="T">操作结果类型。</typeparam>
    /// <param name="action">要在互斥锁内执行的操作。</param>
    /// <returns>操作结果。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="action"/> 为 null。</exception>
    /// <exception cref="ObjectDisposedException">共享资源已经销毁。</exception>
    public T Execute<T>(Func<T> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (SyncRoot)
        {
            ObjectDisposedException.ThrowIf(_references <= 0, this);
            return action();
        }
    }
}
