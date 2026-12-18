using LingFan.Media.Backends.OpenHarmony.Interop;

namespace LingFan.Media.Backends.OpenHarmony.Decoders;

/// <summary>
/// 音频排空与重置分部：EOS 两阶段排空、定位后重置与编码配置重投。
/// </summary>
internal sealed unsafe partial class OpenHarmonyAudioDecoder
{
    /// <inheritdoc/>
    public ValueTask<AudioFrame?> FlushAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureInitialized();
        // 排空循环钉在调度线程（线程亲和）；每次调用取一帧，上层反复调用直到 null。
        AudioFrame? frame = _dispatcher!.Invoke(FlushCore);
        return new ValueTask<AudioFrame?>(frame);
    }

    private AudioFrame? FlushCore()
    {
        FeedInput();
        if (_pendingFrames.Count > 0)
            return _pendingFrames.Dequeue();

        long deadline = System.Diagnostics.Stopwatch.GetTimestamp()
                        + System.Diagnostics.Stopwatch.Frequency * DrainTimeoutSeconds;

        while (!_eosQueued)
        {
            FeedInput();
            if (_pendingInput.Count > 0)
            {
                DrainOutput(5_000);
                if (_pendingFrames.Count > 0)
                    return _pendingFrames.Dequeue();
                if (System.Diagnostics.Stopwatch.GetTimestamp() >= deadline) break;
                continue;
            }
            var err = OhosAudioCodec.OH_AudioCodec_QueryInputBuffer(_codec, out uint index, timeoutUs: 2_000);
            if (err == OhosAvErrCode.Ok)
            {
                nint buffer = OhosAudioCodec.OH_AudioCodec_GetInputBuffer(_codec, index);
                if (buffer != nint.Zero)
                {
                    var attr = new OhosAvBufferAttr { Pts = 0, Size = 0, Offset = 0, Flags = (uint)OhosAvBufferFlags.Eos };
                    OhosMediaCore.OH_AVBuffer_SetBufferAttr(buffer, in attr);
                    _eosQueued = OhosAudioCodec.OH_AudioCodec_PushInputBuffer(_codec, index) == OhosAvErrCode.Ok;
                    if (_eosQueued) break;
                }
            }
            DrainOutput(5_000);
            if (_pendingFrames.Count > 0)
                return _pendingFrames.Dequeue();
            if (System.Diagnostics.Stopwatch.GetTimestamp() >= deadline) break;
        }

        while (true)
        {
            DrainOutput(_eosQueued && !_eosOutputSeen ? 40_000 : 10_000);
            if (_pendingFrames.Count > 0)
                return _pendingFrames.Dequeue();
            if (_eosOutputSeen || _outputTerminated)
                return null;
            if (System.Diagnostics.Stopwatch.GetTimestamp() >= deadline)
            {
                _logger.LogWarning("[OHOS-AUD] EOS 排空超时（{Sec}s）", DrainTimeoutSeconds);
                return null;
            }
        }
    }

    /// <inheritdoc/>
    public void Reset()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_initialized) return;
        _dispatcher!.Invoke(() =>
        {
            OhosAudioCodec.OH_AudioCodec_Flush(_codec);
            OhosAudioCodec.OH_AudioCodec_Start(_codec);
            RequeueCodecConfig();
            while (_pendingInput.Count > 0) _pendingInput.Dequeue().Dispose();
            while (_pendingFrames.Count > 0) _pendingFrames.Dequeue().Dispose();
            _eosQueued = false;
            _eosOutputSeen = false;
            _outputTerminated = false;
            _outputQueryFailed = 0;
            _inputQueryFailed = 0;
        });
    }

    /// <summary>Flush 后重投 AudioSpecificConfig（CODEC_DATA）。</summary>
    private void RequeueCodecConfig()
    {
        var csd = _settings.CodecConfiguration;
        if (csd.IsEmpty) return;
        var err = OhosAudioCodec.OH_AudioCodec_QueryInputBuffer(_codec, out uint index, timeoutUs: 2_000);
        if (err != OhosAvErrCode.Ok) return;
        nint buffer = OhosAudioCodec.OH_AudioCodec_GetInputBuffer(_codec, index);
        if (buffer == nint.Zero || OhosMediaCore.OH_AVBuffer_GetCapacity(buffer) < csd.Length) return;
        nint addr = OhosMediaCore.OH_AVBuffer_GetAddr(buffer);
        if (addr == nint.Zero) return;
        csd.Span.CopyTo(new Span<byte>((void*)addr, csd.Length));
        var attr = new OhosAvBufferAttr { Pts = 0, Size = csd.Length, Offset = 0, Flags = (uint)OhosAvBufferFlags.CodecData };
        OhosMediaCore.OH_AVBuffer_SetBufferAttr(buffer, in attr);
        OhosAudioCodec.OH_AudioCodec_PushInputBuffer(_codec, index);
    }
}
