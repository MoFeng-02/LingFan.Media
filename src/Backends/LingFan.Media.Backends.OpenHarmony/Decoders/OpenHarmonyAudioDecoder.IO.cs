using LingFan.Media.Backends.OpenHarmony.Interop;

namespace LingFan.Media.Backends.OpenHarmony.Decoders;

/// <summary>
/// 音频喂入与排空分部：输入提交、PCM 提取、输出参数回填与 EOS 两阶段排空。
/// </summary>
internal sealed unsafe partial class OpenHarmonyAudioDecoder
{
    private void FeedInput()
    {
        while (_pendingInput.Count > 0)
        {
            var err = OhosAudioCodec.OH_AudioCodec_QueryInputBuffer(_codec, out uint index, timeoutUs: 0);
            if (err == OhosAvErrCode.TryAgainLater)
            {
                // 输入槽满：排空输出腾槽后重试（同步模式无回调，必须主动泵）。
                DrainOutput(timeoutUs: 2_000);
                err = OhosAudioCodec.OH_AudioCodec_QueryInputBuffer(_codec, out index, timeoutUs: 2_000);
                if (err == OhosAvErrCode.TryAgainLater) break;
            }
            if (err != OhosAvErrCode.Ok)
            {
                // InvalidVal/InvalidState 可能是瞬时的：排空输出后有限重试，
                // 连续多次失败才放弃（保留待喂包，由后续调用继续）。
                bool recovered = false;
                for (int retry = 0; retry < 4 && !recovered; retry++)
                {
                    DrainOutput(timeoutUs: 2_000);
                    err = OhosAudioCodec.OH_AudioCodec_QueryInputBuffer(_codec, out index, timeoutUs: 2_000);
                    recovered = err == OhosAvErrCode.Ok;
                }
                if (!recovered)
                {
                    if (++_inputQueryFailed == 1 || _inputQueryFailed % 256 == 0)
                        _logger.LogWarning("[OHOS-AUD] 查询输入缓冲失败：{Err}（保留待喂包，累计 {N} 次）", err, _inputQueryFailed);
                    break;
                }
                _inputQueryFailed = 0;
            }

            nint buffer = OhosAudioCodec.OH_AudioCodec_GetInputBuffer(_codec, index);
            if (buffer == nint.Zero) break;

            var pkt = _pendingInput.Peek();
            int capacity = OhosMediaCore.OH_AVBuffer_GetCapacity(buffer);
            if (capacity < pkt.Data.Length)
            {
                _logger.LogWarning("[OHOS-AUD] 输入缓冲容量 {Cap} 小于包 {Len}，跳过整包（绝不截断）",
                    capacity, pkt.Data.Length);
                _pendingInput.Dequeue();
                pkt.Dispose();
                var empty = new OhosAvBufferAttr { Pts = 0, Size = 0, Offset = 0, Flags = 0 };
                OhosMediaCore.OH_AVBuffer_SetBufferAttr(buffer, in empty);
                OhosAudioCodec.OH_AudioCodec_PushInputBuffer(_codec, index);
                continue;
            }

            _pendingInput.Dequeue();
            try
            {
                nint addr = OhosMediaCore.OH_AVBuffer_GetAddr(buffer);
                if (addr == nint.Zero) continue;
                pkt.Data.Span.CopyTo(new Span<byte>((void*)addr, pkt.Data.Length));
                var attr = new OhosAvBufferAttr
                {
                    Pts = pkt.Timestamp.Ticks / 10,
                    Size = pkt.Data.Length,
                    Offset = 0,
                    Flags = 0,
                };
                OhosMediaCore.OH_AVBuffer_SetBufferAttr(buffer, in attr);
                if (OhosAudioCodec.OH_AudioCodec_PushInputBuffer(_codec, index) == OhosAvErrCode.Ok)
                    _packetsFed++;
            }
            finally
            {
                pkt.Dispose();
            }
        }
    }

    private void DrainOutput(long timeoutUs)
    {
        while (true)
        {
            var err = OhosAudioCodec.OH_AudioCodec_QueryOutputBuffer(_codec, out uint index, timeoutUs);
            if (err == OhosAvErrCode.TryAgainLater) return;
            if (err == OhosAvErrCode.StreamChanged)
            {
                // 输出格式变更（采样率/声道数）：重读输出描述后重试。
                _outputSampleRate = 0;
                _outputChannels = 0;
                continue;
            }
            if (err != OhosAvErrCode.Ok)
            {
                // InvalidVal/InvalidState 在 EOS 子态下可能是瞬时的（仍有缓冲帧未吐）：
                // 短退避重试，连续多次失败才终止，由 FlushCore 的 deadline 兜底。
                if (++_outputQueryFailed == 1 || _outputQueryFailed % 256 == 0)
                    _logger.LogWarning("[OHOS-AUD] 查询输出缓冲失败：{Err}（累计 {N} 次）", err, _outputQueryFailed);
                if (_outputQueryFailed >= 16) { _outputTerminated = true; return; }
                Thread.Sleep(2);
                continue;
            }
            _outputQueryFailed = 0;

            nint buffer = OhosAudioCodec.OH_AudioCodec_GetOutputBuffer(_codec, index);
            bool eos = false;
            try
            {
                if (buffer == nint.Zero) continue;
                if (OhosMediaCore.OH_AVBuffer_GetBufferAttr(buffer, out var attr) != OhosAvErrCode.Ok) continue;
                if ((attr.Flags & (uint)OhosAvBufferFlags.Eos) != 0)
                {
                    _eosOutputSeen = true;
                    eos = true;
                    continue;
                }
                if (attr.Size <= 0) continue;

                EnsureOutputFormat();
                var frame = ExtractFrame(buffer, in attr);
                if (frame is not null)
                {
                    _framesProduced++;
                    _pendingFrames.Enqueue(frame);
                }
            }
            finally
            {
                if (buffer != nint.Zero)
                    OhosAudioCodec.OH_AudioCodec_FreeOutputBuffer(_codec, index);
            }
            if (eos) return;
        }
    }

    /// <summary>首个音频帧前从输出描述回填输出参数（契约义务：产出帧前必须为正）。</summary>
    private void EnsureOutputFormat()
    {
        if (_outputSampleRate > 0 && _outputChannels > 0) return;
        nint fmt = OhosAudioCodec.OH_AudioCodec_GetOutputDescription(_codec);
        if (fmt == nint.Zero)
        {
            // 描述暂不可用：按源参数兜底（首帧后再读）。
            _outputSampleRate = _settings.SourceSampleRate ?? 0;
            _outputChannels = _settings.SourceChannels ?? 0;
            return;
        }
        try
        {
            OhosMediaCore.OH_AVFormat_GetIntValue(fmt, OhosMediaKeys.AudioSampleRate, out int rate);
            OhosMediaCore.OH_AVFormat_GetIntValue(fmt, OhosMediaKeys.AudioChannelCount, out int channels);
            if (rate > 0) _outputSampleRate = rate;
            if (channels > 0) _outputChannels = channels;
            if (OhosMediaCore.OH_AVFormat_GetIntValue(fmt, OhosMediaKeys.AudioSampleFormat, out int sf))
                _outputSampleFormat = (OhosBitsPerSample)sf switch
                {
                    OhosBitsPerSample.S16Le => SampleFormat.S16,
                    OhosBitsPerSample.S32Le => SampleFormat.S32,
                    OhosBitsPerSample.F32Le => SampleFormat.F32,
                    _ => SampleFormat.S16,
                };
            _logger.LogInformation("[OHOS-AUD] 输出格式：{Rate}Hz {Channels}ch {Format}",
                _outputSampleRate, _outputChannels, _outputSampleFormat);
        }
        finally
        {
            OhosMediaCore.OH_AVFormat_Destroy(fmt);
        }
    }

    private AudioFrame? ExtractFrame(nint buffer, in OhosAvBufferAttr attr)
    {
        nint addr = OhosMediaCore.OH_AVBuffer_GetAddr(buffer);
        if (addr == nint.Zero) return null;

        int bytes = attr.Size;
        var pcm = new byte[bytes];
        Marshal.Copy(addr + attr.Offset, pcm, 0, bytes);

        int bytesPerSample = _outputSampleFormat switch
        {
            SampleFormat.S16 => 2,
            SampleFormat.S32 or SampleFormat.F32 => 4,
            _ => 2,
        };
        int channels = Math.Max(1, _outputChannels);
        int frameCount = bytes / (bytesPerSample * channels);
        var pts = attr.Pts >= 0 ? TimeSpan.FromTicks(attr.Pts * 10) : TimeSpan.Zero;
        var duration = _outputSampleRate > 0
            ? TimeSpan.FromSeconds((double)frameCount / _outputSampleRate)
            : TimeSpan.Zero;

        return new AudioFrame(pcm, _outputSampleRate, channels, _outputSampleFormat, pts, duration, frameCount);
    }

}
