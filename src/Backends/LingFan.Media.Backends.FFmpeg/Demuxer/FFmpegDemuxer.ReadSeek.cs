using System.IO;
using System.Runtime.InteropServices;
using LingFan.Media.Backends.FFmpeg.Interop;
using LingFan.Media.Backends.FFmpeg.SafeHandles;

namespace LingFan.Media.Backends.FFmpeg.Demuxer;

// FFmpegDemuxer 的读取核心与定位职责段（部分类，由 FFmpegDemuxer.cs 按职责拆分，编译期等价）。
// ReadPacketCore/SeekCore 同步核心与 SeekAsync 异步壳在此；字段/ctor/其余异步壳在主文件。
internal sealed partial class FFmpegDemuxer
{
    /// <summary>
    /// ReadPacketAsync 的同步核心逻辑。
    /// </summary>
    private unsafe MediaPacket? ReadPacketCore(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        AVFormatContext* fmtCtx = (AVFormatContext*)_formatContextHandle!.DangerousGetHandle();

        // 分配临时 AVPacket
        AVPacket* pkt = FF.av_packet_alloc();
        if (pkt == null)
            throw new InvalidOperationException("av_packet_alloc 失败");

        try
        {
            int ret = FF.av_read_frame(fmtCtx, pkt);

            if (ret < 0)
            {
                if (ret == FF.AVERROR_EOF)
                {
                    // 定位后的首个读请求就遇到流末：落点可能超出可解码范围，或读链路已断开。
                    // 仍按流末返回（上层据此收尾），但留下上下文，便于与「正常播放完毕」区分。
                    if (_logFirstPacketAfterSeek)
                    {
                        _logFirstPacketAfterSeek = false;
                        _logger.LogWarning(
                            "定位后首包即为流末：targetTs={TargetTs}，落点可能超出可解码范围或读链路已断开",
                            _lastSeekTargetTs);
                    }

                    // 流正常结束
                    return null;
                }

                // 非 EOF 错误（数据源中断、容器损坏等）按错误传播，
                // 不以「返回 null = 流结束」掩盖——否则中断表现为无声无息的提前播完。
                // pkt 由 finally 统一释放，此处不重复释放。
                throw new IOException($"av_read_frame 失败: {GetErrorString(ret)} (code={ret})");
            }

            // 引用计数零拷贝：av_packet_clone = av_packet_alloc + av_packet_ref，
            // 共享 FFmpeg 内部 buffer（引用计数 +1，非引用计数包内部自动降级为拷贝），
            // 消除 new byte[] + Marshal.Copy 托管拷贝。
            // 克隆包生命周期由 SafeAVPacketHandle 控制（MediaPacket.Dispose -> av_packet_free -> 引用计数 -1）。
            AVPacket* clone = FF.av_packet_clone(pkt);
            if (clone == null)
                throw new InvalidOperationException("av_packet_clone 失败（内存不足）");
            var owner = new SafeAVPacketHandle((IntPtr)clone);

            ReadOnlyMemory<byte> data = clone->size > 0 && clone->data != null
                ? new NativeBufferMemoryManager((IntPtr)clone->data, (int)clone->size).Memory
                : ReadOnlyMemory<byte>.Empty;

            // 提取时间戳和元数据
            double timeBase = GetTimeBase(fmtCtx, pkt->stream_index);
            TimeSpan timestamp = pkt->pts != FF.AV_NOPTS_VALUE
                ? TimeSpan.FromTicks((long)(pkt->pts * timeBase * TimeSpan.TicksPerSecond))
                : TimeSpan.Zero;
            TimeSpan duration = pkt->duration != 0
                ? TimeSpan.FromTicks((long)(pkt->duration * timeBase * TimeSpan.TicksPerSecond))
                : TimeSpan.Zero;
            bool keyFrame = (pkt->flags & FF.AV_PKT_FLAG_KEY) != 0;

            // 重播归零诊断：SeekAsync 设 _logFirstPacketAfterSeek=true 后，
            // 这里打印 seek 后首包的时间戳，确证「回到起点」落点已回到 约等于0（而非回绕到末关键帧）。
            // 一次性消费：打印后即刻复位，不影响后续读取性能。
            if (_logFirstPacketAfterSeek)
            {
                _logFirstPacketAfterSeek = false;
                _logger.LogInformation(
                    "[SEEK-DIAG] seek 后首包: stream={Stream} pts={Pts} dts={Dts} key={Key} targetTs={TargetTs} " +
                    "(pts≈0 表示已正确回到起点；pts≠0 表示回绕到末关键帧)",
                    pkt->stream_index, timestamp,
                    pkt->dts != FF.AV_NOPTS_VALUE
                        ? TimeSpan.FromTicks((long)(pkt->dts * timeBase * TimeSpan.TicksPerSecond))
                        : TimeSpan.Zero,
                    keyFrame, _lastSeekTargetTs);
            }

            return new MediaPacket(pkt->stream_index, data, timestamp, duration, keyFrame, owner);
        }
        finally
        {
            FF.av_packet_unref(pkt);
            AVPacket* p = pkt;
            FF.av_packet_free(&p);
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// 伪异步：<c>await Task.Run</c> 卸载 av_seek_frame（同步 C 调用）到线程池。
    /// </remarks>
    public async Task<bool> SeekAsync(TimeSpan position, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_opened)
            throw new InvalidOperationException("解封装器尚未打开");

        ct.ThrowIfCancellationRequested();

        // 伪异步：av_seek_frame 为同步 C 调用，Task.Run 仅卸载到线程池。
        // 标记诊断：下个首包打印时间戳，确证回到起点的落点。
        long reqTs = (long)(position.TotalSeconds * FF.AV_TIME_BASE);
        _lastSeekTargetTs = reqTs;
        _logFirstPacketAfterSeek = true;
        return await Task.Run(() => SeekCore(position, ct), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// SeekAsync 的同步核心逻辑。
    /// </summary>
    private unsafe bool SeekCore(TimeSpan position, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        AVFormatContext* fmtCtx = (AVFormatContext*)_formatContextHandle!.DangerousGetHandle();

        // 转换为 FFmpeg 时间戳（AV_TIME_BASE = 微秒）
        long targetTs = (long)(position.TotalSeconds * FF.AV_TIME_BASE);

        int ret;
        if (targetTs <= 0)
        {
            // 重播归零修正：matroska/webm 在流末 EOF 后对「ts=0 + AVSEEK_FLAG_BACKWARD」
            // 会回绕到**末关键帧**（而非起点 0）-> 重播时解码器从靠后的位置产出首帧，
            // 视频比音频(主时钟=0)超前较多，同步器令呈现线程 WaitUntilDue 休眠等主时钟追上 -> 画面冻结。
            // 改用 nearest（flags=0）：落点=最接近 0 的关键帧 = 文件首关键帧@0，杜绝回绕到末关键帧。
            // 兜底：nearest 仍失败则回退 BACKWARD（至少保证能 seek，由诊断日志暴露落点异常）。
            ret = FF.av_seek_frame(fmtCtx, -1, 0, 0);
            if (ret < 0)
                ret = FF.av_seek_frame(fmtCtx, -1, 0, FF.AVSEEK_FLAG_BACKWARD);
        }
        else
        {
            ret = FF.av_seek_frame(fmtCtx, -1, targetTs, FF.AVSEEK_FLAG_BACKWARD);
        }
        if (ret < 0)
        {
            _logger.LogWarning("av_seek_frame 失败: {Error} (code={Ret})", GetErrorString(ret), ret);
            return false;
        }

        _logger.LogDebug("Seek 到 {Position}（归零修正={IsRewind}）", position, targetTs <= 0);
        return true;
    }

}
