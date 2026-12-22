using System.Runtime.InteropServices;
using Android.Media;
using Java.Nio;
using AndroidMediaCodec = Android.Media.MediaCodec;

namespace LingFan.Media.Backends.MediaCodec.Decoders;

/// <summary>
/// 解码入口分部：有界待喂队列与待取帧队列下的背压推进、单帧交付与故障上报。
/// </summary>
internal sealed partial class AndroidVideoDecoder
{
    /// <inheritdoc/>
    public ValueTask<VideoFrame?> DecodeAsync(MediaPacket packet)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureInitialized();
        if (_feedError is not null) throw _feedError;

        if (packet is null)
        {
            VideoFrame? drained = ReadOutput();
            FeedAfterDrain(); // 排空后补喂（理由见 FeedAfterDrain 注释）
            return new ValueTask<VideoFrame?>(drained);
        }

        // 诊断节流：收包节奏。
        // Trace 级：解码线程为实时线程，周期性 Information 写 logcat（双 provider）可达数十 ms，
        // 会周期性延迟解码出帧 -> 队列下探 -> 呈现等帧（卡顿诱因之一），调高日志级别即可查看。
        if ((_packetsFed % LogInterval) == 0)
            _logger.LogTrace("[ANDROID-VID] 收包 #{Count} size={Size} pts={Pts:g} key={Key}",
                _packetsFed, packet.Data.Length, packet.Timestamp, packet.KeyFrame);
        _packetsFed++;

        // 单包先于复制校验：超过已观测输入缓冲容量或待喂队列字节上限的包是不可恢复的媒体数据错误。
        ValidateIncomingPacket(packet.Data.Length);

        // 包所有权归调用方：Core 在 DecodeAsync 返回后立即释放原包。
        // 跨调用保留的必须是独立副本，绝不持有调用方包或其原生数据视图。
        var copy = CopyPacket(packet);
        VideoFrame? reserved = null;
        try
        {
            long stallStart = System.Diagnostics.Stopwatch.GetTimestamp();
            while (true)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_feedError is not null) throw _feedError;

                // 先尽量把已有待喂包送入输入槽，腾出待喂队列容量。
                FeedInput(0);
                bool movedDeferred = TryDrainDeferredInput();

                if (_deferredInput is null)
                {
                    if (TryEnqueueInput(copy))
                    {
                        copy = null;
                    }
                    else
                    {
                        // 队列满：新包进入单包交接槽，总存储仍受上限约束。
                        _deferredInput = copy;
                        copy = null;
                    }
                }
                else if (TryEnqueueInput(copy))
                {
                    copy = null;
                }

                if (copy is null)
                {
                    // 新包已拷入自有存储（待喂队列或交接槽）：返回至多一帧给调用方。
                    FeedInput(0);
                    VideoFrame? frame = reserved ?? ReadOutput();
                    FeedAfterDrain(); // 立刻补喂，否则要等下一个包到来
                    return new ValueTask<VideoFrame?>(frame);
                }

                // 待喂队列与交接槽都满：驱动解码器推进以腾出容量，不丢包。
                // 待取帧队列满时先保留队首帧，腾出一个槽位继续排空输出、归还解码器缓冲。
                bool tookReserved = false;
                if (reserved is null)
                {
                    reserved = TryReservePendingFrame();
                    tookReserved = reserved is not null;
                }

                bool progressed = DrainInto(ProgressWaitUs);
                progressed |= FeedInput(InputWaitUs);
                movedDeferred |= TryDrainDeferredInput();

                if (progressed || movedDeferred || tookReserved)
                    stallStart = System.Diagnostics.Stopwatch.GetTimestamp();
                else if (System.Diagnostics.Stopwatch.GetElapsedTime(stallStart) >= StallTimeout)
                    throw CreateStallException();
            }
        }
        catch
        {
            copy?.Dispose();
            reserved?.Dispose();
            throw;
        }
    }
}
