using LingFan.Media.Backends.OpenHarmony.Interop;

namespace LingFan.Media.Backends.OpenHarmony.Decoders;

/// <summary>
/// 生命周期分部：初始化守卫、Seek 复位与释放（Flush 清缓冲 + Start 恢复 Running）。
/// </summary>
internal sealed unsafe partial class OpenHarmonyVideoDecoder
{
    private void EnsureInitialized()
    {
        if (!_initialized || _codec == nint.Zero)
            throw new InvalidOperationException("OpenHarmonyVideoDecoder 尚未 Initialize。");
    }

    /// <inheritdoc/>
    public void Reset()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_initialized) return;

        // Flush 清空输入输出与参数集缓存，随后 Start 恢复 Running（Flushed 子状态不收包）。
        var err = OhosVideoDecoder.OH_VideoDecoder_Flush(_codec);
        if (err != OhosAvErrCode.Ok)
            _logger.LogWarning("[OHOS-VID] Flush 失败：{Err}", err);
        err = OhosVideoDecoder.OH_VideoDecoder_Start(_codec);
        if (err != OhosAvErrCode.Ok)
            _logger.LogWarning("[OHOS-VID] Flush 后 Start 失败：{Err}", err);

        // CODEC_CONFIG 经 Configure 传入的参数集可能被 Flush 清掉：重投首个关键帧前的
        // 参数集由容器包内 SPS/PPS 承载（MP4 avcC 样本为长度前缀 NAL，参数集在首样本前另行喂入）。
        RequeueCodecConfig();

        while (_pendingInput.Count > 0) _pendingInput.Dequeue().Dispose();
        while (_pendingFrames.Count > 0) _pendingFrames.Dequeue().Dispose();
        ClearReorder();
        _eosQueued = false;
        _eosOutputSeen = false;
        _queryTerminated = false;
    }

    /// <summary>把 Configure 时的参数集作为 CODEC_DATA 输入缓冲重投（Flush 会清参数集缓存）。</summary>
    private void RequeueCodecConfig()
    {
        var csd = _settings.CodecConfiguration;
        if (csd.IsEmpty) return;
        var err = OhosVideoDecoder.OH_VideoDecoder_QueryInputBuffer(_codec, out uint index, timeoutUs: 2_000);
        if (err != OhosAvErrCode.Ok) return;
        nint buffer = OhosVideoDecoder.OH_VideoDecoder_GetInputBuffer(_codec, index);
        if (buffer == nint.Zero || OhosMediaCore.OH_AVBuffer_GetCapacity(buffer) < csd.Length) return;
        nint addr = OhosMediaCore.OH_AVBuffer_GetAddr(buffer);
        if (addr == nint.Zero) return;
        csd.Span.CopyTo(new Span<byte>((void*)addr, csd.Length));
        var attr = new OhosAvBufferAttr
        {
            Pts = 0,
            Size = csd.Length,
            Offset = 0,
            Flags = (uint)OhosAvBufferFlags.CodecData,
        };
        OhosMediaCore.OH_AVBuffer_SetBufferAttr(buffer, in attr);
        OhosVideoDecoder.OH_VideoDecoder_PushInputBuffer(_codec, index);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisposeCore();
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        DisposeCore();
        return ValueTask.CompletedTask;
    }

    private void DisposeCore()
    {
        while (_pendingInput.Count > 0) _pendingInput.Dequeue().Dispose();
        while (_pendingFrames.Count > 0) _pendingFrames.Dequeue().Dispose();
        ClearReorder();

        if (_codec != nint.Zero)
        {
            // Stop 回 Prepared 再 Destroy（Executing 直接 Destroy 部分实现会告警）。
            OhosVideoDecoder.OH_VideoDecoder_Stop(_codec);
            OhosVideoDecoder.OH_VideoDecoder_Destroy(_codec);
            _codec = nint.Zero;
        }
        _initialized = false;

        if (_packetsFed > 0 || _framesProduced > 0)
        {
            _logger.LogInformation("[OHOS-VID] 汇总：喂入={Fed} 产帧={Frames} EOS入队时产帧={AtEos} 输出EOS={EosSeen} 终止={Term} 重排残留={Reorder} 输入受阻={Blocked} 组件={Name} 硬件={Hw}",
                _packetsFed, _framesProduced, _framesAtEos, _eosOutputSeen, _queryTerminated, _reorder.Count, _inputBlocked, _codecName, _hardwareDecoder);
        }
    }
}