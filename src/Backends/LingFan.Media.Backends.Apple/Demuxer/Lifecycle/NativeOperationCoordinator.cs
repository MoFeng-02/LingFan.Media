namespace LingFan.Media.Backends.Apple.Demuxer;

/// <summary>串行执行原生操作，并协调取消、关闭与延迟释放。</summary>
/// <remarks>
/// 关闭先停止接收新操作并取消当前原生读取，再排在全部已登记操作之后释放资源。
/// 同步关闭只由调用方做有界等待；超时后资源仍由关闭任务在安全时点释放。
/// </remarks>
internal sealed class NativeOperationCoordinator
{
    private readonly Action _cancelActive;
    private readonly Action<Exception>? _cancellationError;
    private readonly Action _releaseResources;
    private readonly object _sync = new();
    private Task _tail = Task.CompletedTask;
    private Task? _closeTask;
    private bool _closeRequested;
    private bool _closeCancelsSent;
    private long _generation;
    private bool _reopenRequested;

    /// <summary>初始化生命周期协调器。</summary>
    /// <param name="cancelActive">取消当前原生读取；只触发一次，重复调用允许为空操作。</param>
    /// <param name="cancellationError">取消动作失败时记录；关闭与资源释放仍须继续。</param>
    /// <param name="releaseResources">释放原生资源；只会在全部已登记操作结束后调用一次。</param>
    public NativeOperationCoordinator(Action cancelActive, Action releaseResources,
        Action<Exception>? cancellationError = null)
    {
        _cancelActive = cancelActive ?? throw new ArgumentNullException(nameof(cancelActive));
        _releaseResources = releaseResources ?? throw new ArgumentNullException(nameof(releaseResources));
        _cancellationError = cancellationError;
    }

    /// <summary>是否已请求关闭；关闭后不再接受新操作。</summary>
    public bool IsCloseRequested
    {
        get { lock (_sync) return _closeRequested; }
    }

    /// <summary>把原生操作排入串行队列。</summary>
    /// <typeparam name="T">操作结果类型。</typeparam>
    /// <param name="operation">实际同步原生操作，在线程池执行。</param>
    /// <param name="ct">调用方取消令牌；取消同时通知原生读取。</param>
    /// <param name="discardResult">取消或关闭时释放迟到结果；可为空。</param>
    /// <returns>操作任务。</returns>
    public Task<T> RunAsync<T>(Func<CancellationToken, T> operation, CancellationToken ct,
        Action<T>? discardResult = null)
    {
        ArgumentNullException.ThrowIfNull(operation);
        lock (_sync)
        {
            if (_closeRequested)
                throw new InvalidOperationException("解封装器已关闭，不能再开始原生操作。");

            Task<T> task = RunQueuedAsync(_tail, _generation, operation, ct, discardResult);
            _tail = task;
            return task;
        }
    }

    /// <summary>请求关闭并返回最终资源释放任务；重复调用共享同一任务。</summary>
    public Task CloseAsync()
    {
        lock (_sync)
        {
            if (_closeTask is not null) return _closeTask;
            _closeRequested = true;
            if (_closeCancelsSent) return _closeTask!;
            _closeCancelsSent = true;
            _closeTask = CloseAfterAsync(_tail);
            _tail = _closeTask;
        }

        // 取消不能等前面的操作自然结束，否则阻塞的原生读取永远无法进入关闭任务。
        // 即使上次的延迟释放仍在进行，本次调用仍须返回已创建的同一个关闭任务。
        // 取消异常不阻断已经进入队列的资源释放，原始关闭任务仍向调用方公开。
        try { _cancelActive(); }
        catch (Exception ex) { _cancellationError?.Invoke(ex); }
        return _closeTask;
    }

    /// <summary>同步等待关闭，达到上限即返回；不会在资源仍在使用时提前销毁。</summary>
    /// <param name="timeout">等待上限。</param>
    /// <returns>关闭及资源释放是否已经完成。</returns>
    public bool WaitForClose(TimeSpan timeout)
    {
        Task close = CloseAsync();
        if (!close.IsCompleted && !close.Wait(timeout)) return false;
        close.GetAwaiter().GetResult();
        return true;
    }

    /// <summary>异步等待关闭，达到上限即返回，不阻塞调用线程。</summary>
    /// <param name="timeout">等待上限。</param>
    /// <returns>关闭及资源释放是否已经完成。</returns>
    public async Task<bool> WaitForCloseAsync(TimeSpan timeout)
    {
        Task close = CloseAsync();
        try
        {
            await close.WaitAsync(timeout).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    /// <summary>请求关闭但不等待释放；用于新会话接管前阻断旧读取并取消当前 reader。</summary>
    /// <returns>关闭及旧资源释放任务。</returns>
    public Task RequestClose()
    {
        lock (_sync) _reopenRequested = true;
        return CloseAsync();
    }

    /// <summary>等待旧资源释放后建立新一代会话；此后旧代际操作不能再触碰新 reader。</summary>
    /// <param name="close">上一次关闭任务。</param>
    /// <param name="ct">等待旧原生操作退出时的取消令牌。</param>
    public async Task ReopenAsync(Task close, CancellationToken ct)
    {
        await RunReopenedAsync(close, _ => true, ct).ConfigureAwait(false);
    }

    private async Task<T> RunQueuedAsync<T>(Task previous, long operationGeneration,
        Func<CancellationToken, T> operation, CancellationToken ct, Action<T>? discardResult)
    {
        try { await previous.ConfigureAwait(false); }
        catch
        {
            // 前序异常由其调用方观察，不能把后续读取与最终关闭一并毒化。
        }

        ct.ThrowIfCancellationRequested();
        if (IsCloseRequested || HasReopenRequested() || operationGeneration != Volatile.Read(ref _generation))
            throw new OperationCanceledException("解封装器已关闭或已由新会话接管。");

        using var registration = ct.Register(_cancelActive);
        T result = default!;
        Exception? operationError = null;
        try
        {
            result = await Task.Run(() => operation(ct), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            operationError = ex;
        }
        if (ct.IsCancellationRequested || HasReopenRequested()
            || (IsCloseRequested && operationGeneration == Volatile.Read(ref _generation))
            || operationGeneration != Volatile.Read(ref _generation))
        {
            discardResult?.Invoke(result);
            ct.ThrowIfCancellationRequested();
            throw new OperationCanceledException("原生操作已随解封装器关闭而取消。");
        }
        if (operationError is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(operationError).Throw();
        return result;
    }

    private bool HasReopenRequested()
    {
        lock (_sync) return _reopenRequested;
    }
    /// <summary>在新一代中执行建立操作，承接在旧会话释放任务之后，不与旧资源清理并发。</summary>
    /// <typeparam name="T">建立操作结果类型。</typeparam>
    /// <param name="close">上一代关闭及释放任务。</param>
    /// <param name="operation">建立新一代资源的操作。</param>
    /// <param name="ct">调用方取消令牌。</param>
    /// <returns>建立操作的结果。</returns>
    public Task<T> RunReopenedAsync<T>(Task close, Func<CancellationToken, T> operation, CancellationToken ct)
    {
        lock (_sync)
        {
            if (!ReferenceEquals(_closeTask, close) || !_reopenRequested)
                throw new InvalidOperationException("解封装器已有另一代会话，不能重复接管。");
            _closeTask = null;
            _closeRequested = false;
            _closeCancelsSent = false;
            _reopenRequested = false;
            long generation = ++_generation;
            Task<T> task = RunQueuedAsync(close, generation, operation, ct, discardResult: null);
            _tail = task;
            return task;
        }
    }
    private async Task CloseAfterAsync(Task previous)
    {
        // 不在持锁调用 CloseAsync 的线程内联释放资源。
        await Task.Yield();
        try { await previous.ConfigureAwait(false); }
        catch
        {
            // 关闭必须继续清理，读取异常仍由原读取任务的调用方观察。
        }
        _releaseResources();
    }
}
