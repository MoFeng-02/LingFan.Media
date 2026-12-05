using System.Runtime.ExceptionServices;
using System.Runtime.Versioning;

namespace LingFan.Media.Outputs.Wasapi;

// WasapiRenderLoop 的播放控制职责段（部分类，按职责拆分，编译期等价）。
// Pause/Resume/BeginStreaming（preroll 起播）/Flush，全部经 RunControl 封送到 STA 渲染线程；
// 字段与提交编排在主文件。
internal sealed partial class WasapiRenderLoop
{
    /// <inheritdoc cref="WasapiOutput.Pause"/>
    public void Pause()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_initialized || _audioClientPtr == IntPtr.Zero) return;
        RunControl(() =>
        {
            // 先取「已播媒体秒数」再停设备：恢复时作为主时钟媒体域偏移，使设备游标
            // 经 Reset 归零后仍能续上媒体时间线（见 Resume / CaptureStartAnchor）。
            // 幂等：重复 Pause（设备已停）不得用清空后的缓冲重算锚点，否则恢复位置回退。
            if (_deviceRunning)
                _playedAtPauseSec = _mediaOffsetSec + CurrentStreamPlayedSec();
            int hr = _audioClientStop!(_audioClientPtr);
            _deviceRunning = false;
            // 暂停即冻结播放墙钟：GetPlaybackPositionDirect 以 wallElapsed 做可闻近似与
            // bias 校准锚，暂停期间继续走表会让恢复后的时钟把暂停时长计入播放进度。
            _startStopwatch?.Stop();
            // AUDCLNT_E_DEVICE_INVALIDATED（设备移除）与 AUDCLNT_E_NOT_INITIALIZED（未初始化）
            // 在 Stop() 上下文中均可安全忽略；其余失败码仍告警。
            if (hr < 0
                && hr != WasapiInterop.AUDCLNT_E_DEVICE_INVALIDATED
                && hr != WasapiInterop.AUDCLNT_E_NOT_INITIALIZED)
            {
                _logger.LogWarning("IAudioClient.Stop 失败：HRESULT=0x{HR:X8}", hr);
            }
        });
    }

    /// <inheritdoc cref="WasapiOutput.Resume"/>
    /// <remarks>
    /// 重播（Ended->Playing）健壮性：自然 Ended 时客户端仍 Running（尾音由设备自然放完，不主动 Stop），
    /// 重播若直接 Start 会得 <c>AUDCLNT_E_NOT_STOPPED</c>（具名常量见 <see cref="WasapiInterop"/>）。故先 Stop（幂等，已停止亦 S_OK）
    /// 再 Reset（丢弃残留未播缓冲，避免重播开头混入上一次尾音）最后 Start，形成确定的「停止->清空->启动」序列。
    /// 首次播放（从未 Start）与恢复暂停（Pause 已 Stop）场景下 Stop 均为幂等空操作，无副作用。
    /// </remarks>
    public void Resume()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_initialized || _audioClientPtr == IntPtr.Zero) return;
        RunControl(() =>
        {
            // 恢复/重播统一「停止->清空->启动」：Reset 丢弃未播残留（重播防上一遍尾音混入；
            // 暂停恢复防已提交未播的旧样本在墙钟基准归零后被当作新播放重放）。
            // 恢复路径的连续性由主时钟媒体域偏移承接（见 CaptureStartAnchor(MediaOffsetSec)），
            // 被丢弃的至多一个设备缓冲（约 100ms）样本属可接受的恢复瞬态。
            // 1. 停止（幂等，忽略返回：Stop 在任意合法态均安全）
            _audioClientStop!(_audioClientPtr);
            // 2. 清空残留缓冲（不改动客户端 Running/Stopped 状态，仅丢弃未播样本）
            _audioClientReset!(_audioClientPtr);
            // 3. 启动
            int hr = _audioClientStart!(_audioClientPtr);
            if (hr < 0)
                _logger.LogWarning("IAudioClient.Start 失败：HRESULT=0x{HR:X8}", hr);
            else
                _deviceRunning = true;

            // 恢复播放路径：立即启动，清除 preroll 状态（避免 WriteFrame 误触发自动启动）。
            _prerollStarted = true;
            _prerollPending = false;
            _primeTcs = null;

            // 捕获启动锚点：墙钟基准归零重计，主时钟媒体域偏移设为本次 Start 前的已播秒数
            // （设备游标经 Reset 归零后从 0 重新累计，加偏移即续上媒体时间线；首播偏移为 0）。
            CaptureStartAnchor(_playedAtPauseSec);
        });
    }

    /// <inheritdoc cref="WasapiOutput.BeginStreamingAsync"/>
    /// <remarks>
    /// 解决起播静默窗：WASAPI 共享模式下，若在空缓冲上直接 Start，音频引擎会瞬间
    /// 抓取静音进系统混音缓冲，真实 PCM 排在其后才可闻 -> 起播出现静默窗。
    /// 本方法只做 Stop->Reset 并 arm preroll（不 Start）；提交循环把真实 PCM 写满设备缓冲后，
    /// <see cref="WriteFrame"/> 在 padding 达标时自动 Start，引擎抓取的是真实数据 -> 无静默窗。
    /// 返回的任务在自动 Start 后完成（或由超时兜底强制 Start，防无音频轨/极短片段挂起 PlayAsync）。
    /// </remarks>
    public ValueTask BeginStreamingAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        // preroll 必须在 OpenAsync 之后、首帧之前 arm，即使设备尚未 Initialize
        // （如 FFmpeg+AAC 采样率延迟到首帧回填的场景）：若因未初始化而跳过 arm，
        // 渲染线程首帧惰性 Initialize 后才到 WriteFrame，此时已错过 arm，设备永不 Start，形成音频饥饿死锁。
        // 故 preroll 无条件 arm；仅 Stop/Reset 这类需有效客户端对象的操作在客户端有效时执行
        // （_audioClientPtr 仅在 InitializeImpl 成功后才非 Zero，与 _initialized 等价）。
        if (_audioClientPtr != IntPtr.Zero)
        {
            RunControl(() =>
            {
                _audioClientStop!(_audioClientPtr);
                _audioClientReset!(_audioClientPtr);
                _deviceRunning = false;
            });
        }
        _prerollStarted = false;
        _prerollPending = true;
        _primeTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        return new ValueTask(WaitForPrimeAsync(ct));
    }

    private async Task WaitForPrimeAsync(CancellationToken ct)
    {
        if (_primeTcs == null) return;
        var tcs = _primeTcs;
        var timeout = Task.Delay(PrimeTimeoutMs, ct);
        var completed = await Task.WhenAny(tcs.Task, timeout);
        if (completed != tcs.Task)
        {
            // 超时兜底：强制启动，避免 PlayAsync 在"无音频轨/极短片段"场景挂起。
            // 守卫：惰性初始化场景下 600ms 兜底可能在设备尚未 Initialize 前触发，
            // 此时 _audioClientStart 委托为 null，调用会 NRE；仅在 _initialized 下强制 Start。
            RunControl(() =>
            {
                if (_prerollPending && !_prerollStarted && _initialized && _audioClientPtr != IntPtr.Zero)
                {
                    int hr = _audioClientStart!(_audioClientPtr);
                    if (hr >= 0)
                    {
                        _deviceRunning = true;
                        CaptureStartAnchor();
                        _prerollStarted = true;
                        _prerollPending = false;
                    }
                }
            });
        }
        // timeout 是 Task.Delay：只会以取消结束（ct 触发），不会故障——仅豁免取消，其余异常照抛。
        try { await timeout; } catch (OperationCanceledException) { }
    }

    /// <inheritdoc cref="WasapiOutput.Flush"/>
    public void Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_initialized || _audioClientPtr == IntPtr.Zero) return;
        RunControl(() =>
        {
            int hr = _audioClientReset!(_audioClientPtr);
            _prerollPending = false;   // Seek/Flush 后清除 preroll 状态
            // 重播（Ended->Playing）场景下，自然 Ended 时客户端仍 Running（尾音由设备自然放完，不主动 Stop），
            // 此时调 Reset 会返回 AUDCLNT_E_NOT_STOPPED——属良性（后序 Resume 会 Stop->Reset->Start 正确清空并启动），
            // 不记入警告避免噪音。其余失败码仍告警。
            if (hr < 0 && hr != WasapiInterop.AUDCLNT_E_NOT_STOPPED)
                _logger.LogWarning("IAudioClient.Reset 失败：HRESULT=0x{HR:X8}", hr);
        });
    }
}
