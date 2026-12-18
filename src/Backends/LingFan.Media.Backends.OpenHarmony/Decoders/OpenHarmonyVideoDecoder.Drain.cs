using LingFan.Media.Backends.OpenHarmony.Interop;

namespace LingFan.Media.Backends.OpenHarmony.Decoders;

/// <summary>
/// 输出排空分部：同步查询输出缓冲、提取帧入重排缓冲；EOS 两阶段排空协议。
/// </summary>
internal sealed partial class OpenHarmonyVideoDecoder
{
    private bool _eosQueued;
    private bool _eosOutputSeen;
    private bool _queryTerminated;
    private int _outputQueryFailed;
    private int _framesAtEos;

    // EOS 排空总超时兜底：正常排空远快于此，仅防解码器异常时死锁挂死呈现线程。
    private const int DrainTimeoutSeconds = 5;

    /// <summary>排空当前可用输出；timeoutUs 是单次查询的等待上限，取到 EOS 或查询失败即止。</summary>
    private void DrainOutput(long timeoutUs)
    {
        while (true)
        {
            var err = OhosVideoDecoder.OH_VideoDecoder_QueryOutputBuffer(_codec, out uint index, timeoutUs);
            if (err == OhosAvErrCode.TryAgainLater) return;
            if (err == OhosAvErrCode.StreamChanged)
            {
                // 输出格式变更（分辨率/stride/色彩）：重读输出描述后重试查询，不算错误。
                _outputFormatRead = false;
                EnsureOutputFormat();
                continue;
            }
            if (err != OhosAvErrCode.Ok)
            {
                // 官方状态矩阵：Query 系接口仅 Running 态可调，EndOfStream 态返回 InvalidState。
                // EOS 入队后解码器可能短暂处于状态过渡（仍有缓冲帧未吐）：记录但不立即终止，
                // 返回让 FlushAsync 主循环继续泵（官方示例为单线程交替输入/输出循环），由 deadline 兜底。
                if (++_outputQueryFailed == 1 || _outputQueryFailed % 256 == 0)
                    _logger.LogWarning("[OHOS-VID] 查询输出缓冲失败：{Err}（累计 {N} 次）", err, _outputQueryFailed);
                return;
            }
            _outputQueryFailed = 0;

            nint buffer = OhosVideoDecoder.OH_VideoDecoder_GetOutputBuffer(_codec, index);
            bool eos = false;
            try
            {
                if (buffer == nint.Zero)
                {
                    _logger.LogWarning("[OHOS-VID] 输出缓冲 {Index} 为空", index);
                    continue;
                }
                if (OhosMediaCore.OH_AVBuffer_GetBufferAttr(buffer, out var attr) != OhosAvErrCode.Ok)
                {
                    _logger.LogWarning("[OHOS-VID] 输出缓冲 {Index} 属性读取失败", index);
                    continue;
                }

                if ((attr.Flags & (uint)OhosAvBufferFlags.Eos) != 0)
                {
                    _eosOutputSeen = true;
                    eos = true;
                    continue;
                }
                if (attr.Size <= 0) continue;

                EnsureOutputFormat();
                VideoFrame? frame = ExtractFrame(buffer, in attr);
                if (frame is not null)
                {
                    _framesProduced++;
                    PushFrameOrdered(frame);
                }
            }
            finally
            {
                // Buffer 模式必须释放输出缓冲以归还解码器（拷贝已完成后）。
                if (buffer != nint.Zero)
                    OhosVideoDecoder.OH_VideoDecoder_FreeOutputBuffer(_codec, index);
            }
            if (eos) return;
        }
    }

    /// <inheritdoc/>
    public ValueTask<VideoFrame?> FlushAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureInitialized();

        FeedInput();

        // 已有可交付帧：立即返回，不阻塞在 EOS 入队上。
        if (_pendingFrames.Count > 0)
            return new ValueTask<VideoFrame?>(_pendingFrames.Dequeue());

        long deadline = System.Diagnostics.Stopwatch.GetTimestamp()
                        + System.Diagnostics.Stopwatch.Frequency * DrainTimeoutSeconds;

        // 阶段 1：EOS 入队。官方示例形态：EOS flag 附在最后一个数据包（FeedInput(attachEosToLast)），
        // 解码器自然过渡到 EndOfStream；待喂队列必须先排空，否则剩余包永久丢失。
        while (!_eosQueued)
        {
            FeedInput(attachEosToLast: true);
            if (_eosQueued)
            {
                _framesAtEos = _framesProduced;
                break;
            }
            if (_pendingInput.Count > 0)
            {
                DrainOutput(5_000);
                if (_pendingFrames.Count > 0)
                    return new ValueTask<VideoFrame?>(_pendingFrames.Dequeue());
                if (System.Diagnostics.Stopwatch.GetTimestamp() >= deadline)
                {
                    _logger.LogWarning("[OHOS-VID] EOS 入队受阻：待喂 {Pending} 包未入解码器", _pendingInput.Count);
                    break;
                }
                continue;
            }
            // 待喂已空但 EOS 未附上（最后一包已喂过）：补一个空 EOS 包。
            DrainOutput(5_000);
            if (_pendingFrames.Count > 0)
                return new ValueTask<VideoFrame?>(_pendingFrames.Dequeue());
            if (TryPushEos())
            {
                _eosQueued = true;
                _framesAtEos = _framesProduced;
                break;
            }
            if (System.Diagnostics.Stopwatch.GetTimestamp() >= deadline)
            {
                _logger.LogWarning("[OHOS-VID] EOS 入队超时（{Sec}s）", DrainTimeoutSeconds);
                break;
            }
        }

        // 阶段 2：排空输出直到解码器回报输出 EOS（官方示例为单线程交替泵循环）。
        // InvalidState 不立即终止：EOS 后状态过渡期仍可能有缓冲帧，持续泵到 deadline。
        while (true)
        {
            DrainOutput(_eosQueued && !_eosOutputSeen ? 40_000 : 10_000);
            if (_pendingFrames.Count > 0)
                return new ValueTask<VideoFrame?>(_pendingFrames.Dequeue());
            if (_eosOutputSeen)
            {
                FlushReorder(force: true);
                if (_pendingFrames.Count > 0)
                    return new ValueTask<VideoFrame?>(_pendingFrames.Dequeue());
                return new ValueTask<VideoFrame?>((VideoFrame?)null);
            }
            if (System.Diagnostics.Stopwatch.GetTimestamp() >= deadline)
            {
                _logger.LogWarning("[OHOS-VID] EOS 排空超时（{Sec}s，未见输出 EOS，产帧={Frames}）", DrainTimeoutSeconds, _framesProduced);
                FlushReorder(force: true);
                if (_pendingFrames.Count > 0)
                    return new ValueTask<VideoFrame?>(_pendingFrames.Dequeue());
                return new ValueTask<VideoFrame?>((VideoFrame?)null);
            }
            // 未见 EOS 且查询失败：短暂退避后继续泵（状态过渡期）。
            if (_outputQueryFailed > 0) Thread.Sleep(2);
        }
    }
}
