using LingFan.Media.Backends.OpenHarmony.Interop;

namespace LingFan.Media.Backends.OpenHarmony.Decoders;

/// <summary>
/// 输入喂入分部：待喂队列到解码器输入缓冲（同步查询），绝不截断/静默丢包。
/// </summary>
internal sealed unsafe partial class OpenHarmonyVideoDecoder
{
    private readonly Queue<PendingPacket> _pendingInput = new();
    private readonly Queue<VideoFrame> _pendingFrames = new();

    private int _inputBlocked;
    private int _inputQueryFailed;

    /// <summary>尽可能把待喂包拷入解码器输入缓冲并提交；输入受阻时主动排空输出腾槽。</summary>
    /// <param name="attachEosToLast">true 时把 EOS flag 附在最后一个数据包（官方示例形态，解码器自然过渡到 EndOfStream）。</param>
    private void FeedInput(bool attachEosToLast = false)
    {
        while (_pendingInput.Count > 0)
        {
            var err = OhosVideoDecoder.OH_VideoDecoder_QueryInputBuffer(_codec, out uint index, timeoutUs: 0);
            if (err == OhosAvErrCode.TryAgainLater)
            {
                _inputBlocked++;
                // 输入槽满说明解码器积压了输出：主动排空一轮腾出输入槽，
                // 而不是把包留在队列里干等（同步模式无回调通知，必须主动泵）。
                DrainOutput(timeoutUs: 2_000);
                if (_queryTerminated) break;
                var retry = OhosVideoDecoder.OH_VideoDecoder_QueryInputBuffer(_codec, out index, timeoutUs: 2_000);
                if (retry != OhosAvErrCode.Ok) break; // 仍无槽：保留包待下次 DecodeAsync
                err = retry;
            }
            if (err != OhosAvErrCode.Ok)
            {
                // 节流：同一错误每 256 次记一条，避免告警风暴冲掉关键日志。
                if (++_inputQueryFailed == 1 || _inputQueryFailed % 256 == 0)
                    _logger.LogWarning("[OHOS-VID] 查询输入缓冲失败：{Err}（保留待喂包，累计 {N} 次）", err, _inputQueryFailed);
                break;
            }

            nint buffer = OhosVideoDecoder.OH_VideoDecoder_GetInputBuffer(_codec, index);
            if (buffer == nint.Zero)
            {
                _logger.LogWarning("[OHOS-VID] 输入缓冲 {Index} 为空，保留待喂包", index);
                break;
            }

            // 先 Peek 不 Dequeue：确认能安全喂入才出队，任何分支不得静默丢包。
            var pkt = _pendingInput.Peek();
            int capacity = OhosMediaCore.OH_AVBuffer_GetCapacity(buffer);
            if (capacity < pkt.Data.Length)
            {
                // 装不下必须整包跳过、绝不截断喂入：截断的 NAL 会污染后续帧参考。
                _logger.LogWarning("[OHOS-VID] 输入缓冲容量 {Cap} 小于包 {Len}，跳过整包（绝不截断）",
                    capacity, pkt.Data.Length);
                _pendingInput.Dequeue();
                pkt.Dispose();
                // 该输入槽未使用：提交空属性归还（size=0 不产帧）。
                var empty = new OhosAvBufferAttr { Pts = 0, Size = 0, Offset = 0, Flags = 0 };
                OhosMediaCore.OH_AVBuffer_SetBufferAttr(buffer, in empty);
                OhosVideoDecoder.OH_VideoDecoder_PushInputBuffer(_codec, index);
                continue;
            }

            _pendingInput.Dequeue();
            try
            {
                if (pkt.Duration > TimeSpan.Zero) _frameDurationHint = pkt.Duration;
                nint addr = OhosMediaCore.OH_AVBuffer_GetAddr(buffer);
                if (addr == nint.Zero)
                {
                    _logger.LogWarning("[OHOS-VID] 输入缓冲地址为空，跳过整包");
                    continue;
                }
                pkt.Data.Span.CopyTo(new Span<byte>((void*)addr, pkt.Data.Length));

                uint flags = pkt.KeyFrame ? (uint)OhosAvBufferFlags.SyncFrame : 0u;
                // 官方示例形态：EOS flag 附在最后一个数据包，解码器自然过渡到 EndOfStream。
                if (attachEosToLast && _pendingInput.Count == 0)
                {
                    flags |= (uint)OhosAvBufferFlags.Eos;
                    _eosQueued = true;
                }
                var attr = new OhosAvBufferAttr
                {
                    Pts = pkt.Timestamp.Ticks / 10,
                    Size = pkt.Data.Length,
                    Offset = 0,
                    Flags = flags,
                };
                // 帧时长随包透传（输出帧 Duration 供同步器与重排容差使用）。
                if (pkt.Duration > TimeSpan.Zero)
                {
                    nint param = OhosMediaCore.OH_AVFormat_Create();
                    if (param != nint.Zero)
                    {
                        OhosMediaCore.OH_AVFormat_SetLongValue(param, OhosMediaKeys.BufferDuration, pkt.Duration.Ticks / 10);
                        OhosMediaCore.OH_AVBuffer_SetParameter(buffer, param);
                        OhosMediaCore.OH_AVFormat_Destroy(param);
                    }
                }
                OhosMediaCore.OH_AVBuffer_SetBufferAttr(buffer, in attr);
                var pushErr = OhosVideoDecoder.OH_VideoDecoder_PushInputBuffer(_codec, index);
                if (pushErr != OhosAvErrCode.Ok)
                    _logger.LogWarning("[OHOS-VID] 提交输入缓冲失败：{Err}（该包丢失）", pushErr);
                else
                    _packetsFed++;
            }
            finally
            {
                pkt.Dispose();
            }
        }
    }

    /// <summary>把 EOS 标记推入一个输入缓冲（FlushAsync 阶段 1）。</summary>
    /// <returns>是否成功入队。</returns>
    private bool TryPushEos()
    {
        var err = OhosVideoDecoder.OH_VideoDecoder_QueryInputBuffer(_codec, out uint index, timeoutUs: 2_000);
        if (err != OhosAvErrCode.Ok) return false;
        nint buffer = OhosVideoDecoder.OH_VideoDecoder_GetInputBuffer(_codec, index);
        if (buffer == nint.Zero) return false;
        var attr = new OhosAvBufferAttr
        {
            Pts = 0,
            Size = 0,
            Offset = 0,
            Flags = (uint)OhosAvBufferFlags.Eos,
        };
        OhosMediaCore.OH_AVBuffer_SetBufferAttr(buffer, in attr);
        return OhosVideoDecoder.OH_VideoDecoder_PushInputBuffer(_codec, index) == OhosAvErrCode.Ok;
    }
}
