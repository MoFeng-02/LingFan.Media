namespace LingFan.Media.Outputs.OHAudio;

// 起播预填充分部：BeginStreamingAsync arm、首段真实 PCM 达标自动 Start、超时兜底。
// 本分部不含指针操作：异步等待不可出现在 unsafe 上下文（await in unsafe context）。
internal sealed partial class OHAudioOutput
{
    // 预填充目标：环形缓冲容量的 1/4——足够设备启动抓取真实数据，又不拖延起播。
    private const int PrerollFillDivisor = 4;
    // 预填充超时兜底（毫秒）：无音频数据/极短片段/解码异常时强制 Start，防 PlayAsync 挂起。
    private const int PrimeTimeoutMs = 600;

    private volatile bool _prerollPending; // BeginStreamingAsync 已 arm，等待预填充达标
    private volatile bool _prerollStarted; // 预填充已自动 Start（幂等）
    private TaskCompletionSource<bool>? _primeTcs;

    /// <inheritdoc/>
    public ValueTask BeginStreamingAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        // preroll 必须在首帧提交前 arm，即使输出尚未 Initialize：解码器输出采样率可能延迟到首帧才回填
        // （MediaPlayer.Open 仅当解码器当时已知采样率/声道数才显式 Initialize）。若此处因未初始化而跳过 arm，
        // 首帧 Submit 惰性 Initialize 后便错过 arm，设备永不 Start，形成音频饥饿死锁。
        lock (_gate)
        {
            _prerollStarted = false;
            _prerollPending = true;
            _primeTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        return new ValueTask(WaitForPrimeAsync(ct));
    }

    private async Task WaitForPrimeAsync(CancellationToken ct)
    {
        var tcs = _primeTcs;
        if (tcs is null)
            return;
        var timeout = Task.Delay(PrimeTimeoutMs, ct);
        var completed = await Task.WhenAny(tcs.Task, timeout).ConfigureAwait(false);
        if (completed == tcs.Task)
            return;
        // 取消（停机）直接返回；仅超时哨兵完成时进入兜底启动
        try
        {
            await timeout.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        // 超时兜底：设备已初始化而环内尚未达到预填充目标时启动设备（回调侧不足部分补零），避免起播永久等待。
        // 延迟初始化场景（尚未 Initialize）不在此强制启动：首帧 Submit 惰性初始化后由 TryStartPreroll 启动。
        int ret = OhAudioOk;
        bool attempted = false;
        lock (_gate)
        {
            if (_prerollPending && !_prerollStarted && !_disposed && _initialized && _renderer != IntPtr.Zero)
            {
                attempted = true;
                ret = OH_AudioRenderer_Start(_renderer);
                if (ret == OhAudioOk)
                {
                    _prerollStarted = true;
                    _prerollPending = false;
                    _primeTcs?.TrySetResult(true);
                }
            }
        }
        if (attempted && ret != OhAudioOk)
            _logger.LogWarning("[OHAUDIO] 超时兜底启动渲染器失败：code={Code}", ret);
    }

    /// <summary>预填充自动启动：首段真实 PCM 入缓冲达标即 Start（幂等，提交侧调用）。</summary>
    private void TryStartPreroll()
    {
        if (!_prerollPending || _prerollStarted)
            return;
        lock (_gate)
        {
            if (!_prerollPending || _prerollStarted || _disposed || _renderer == IntPtr.Zero)
                return;
            if (_count < _ring.Length / PrerollFillDivisor)
                return;
            if (OH_AudioRenderer_Start(_renderer) != OhAudioOk)
                return;
            _prerollStarted = true;
            _prerollPending = false;
            _primeTcs?.TrySetResult(true);
        }
    }
}
