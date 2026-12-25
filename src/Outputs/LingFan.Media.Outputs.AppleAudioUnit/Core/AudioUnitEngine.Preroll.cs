using System.Runtime.Versioning;
using LingFan.Media.Apple.Shared;

namespace LingFan.Media.Outputs.AppleAudioUnit;

/// <summary>
/// 起播预填充分部（与 WASAPI preroll 同构）：BeginStreaming arm、首段真实 PCM 达标自动 Start、超时兜底。
/// 部分类，由 AudioUnitEngine.cs 按职责拆分，编译期等价。
/// </summary>
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("ios")]
[SupportedOSPlatform("maccatalyst")]
public sealed partial class AudioUnitEngine
{
    // 起播预填充：BeginStreaming arm 后，首段真实 PCM 写入环形缓冲达标即自动 Start——
    // 设备启动即抓取真实数据，主时钟随其从 0 起跑，无起播静默窗。
    private volatile bool _prerollPending;   // BeginStreaming 已 arm，等待预填充达标
    private volatile bool _prerollStarted;   // 预填充已自动 Start（幂等）
    private TaskCompletionSource<bool>? _primeTcs; // 预填充完成信号（BeginStreaming 重建）
    // 预填充目标：环形缓冲容量的 1/4（125ms）——足够设备启动抓取真实数据，又不拖延起播。
    private const int PrerollFillDivisor = 4;
    // 预填充超时兜底：无音频轨/极短片段/解码异常时强制 Start，防 PlayAsync 挂起（与 WASAPI 同量级）。
    private const int PrimeTimeoutMs = 600;

    /// <summary>
    /// 起播预填充：arm 后由提交侧在首段真实 PCM 入缓冲达标时自动 Start，
    /// 返回的任务在设备启动后完成（或超时兜底强制 Start）。设备启动即抓取真实数据，无起播静默窗。
    /// </summary>
    /// <param name="ct">取消令牌（超时兜底与取消共用）。</param>
    public ValueTask BeginStreaming(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_gate) _paused = false;
        if (!_initialized || _audioUnit == IntPtr.Zero) return ValueTask.CompletedTask;
        _prerollStarted = false;
        _prerollPending = true;
        _primeTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        return new ValueTask(WaitForPrimeAsync(ct));
    }

    private async Task WaitForPrimeAsync(CancellationToken ct)
    {
        var tcs = _primeTcs;
        if (tcs == null) return;
        var timeout = Task.Delay(PrimeTimeoutMs, ct);
        var completed = await Task.WhenAny(tcs.Task, timeout).ConfigureAwait(false);
        if (completed != tcs.Task)
        {
            // 超时兜底：强制启动（无音频轨/极短片段/解码异常），防 PlayAsync 挂起。
            lock (_gate)
            {
                if (_prerollPending && !_prerollStarted && !_disposed && _audioUnit != IntPtr.Zero)
                {
                    if (AppleRuntime.AudioOutputUnitStart(_audioUnit) == NoErr)
                    {
                        _prerollStarted = true;
                        _prerollPending = false;
                    }
                }
            }
        }
    }

    /// <summary>预填充自动启动：首段真实 PCM 入缓冲达标即 Start（幂等，提交侧调用）。</summary>
    private void TryStartPreroll()
    {
        if (!_prerollPending || _prerollStarted) return;
        lock (_gate)
        {
            if (!_prerollPending || _prerollStarted || _disposed || _audioUnit == IntPtr.Zero) return;
            if (_count < _ring.Length / PrerollFillDivisor) return;
            if (AppleRuntime.AudioOutputUnitStart(_audioUnit) != NoErr) return;
            _prerollStarted = true;
            _prerollPending = false;
            _primeTcs?.TrySetResult(true);
        }
    }
}
