using System.Buffers;

namespace LingFan.Media.Backends.OpenHarmony.Decoders;

/// <summary>
/// 解码器待喂包的独立快照：在 <c>DecodeAsync</c> 内拷出数据与时间信息，不持有调用方的
/// <see cref="MediaPacket"/>。管线在 <c>DecodeAsync</c> 返回后立即释放原包（连同其租借缓冲），
/// 输入槽受阻而留队重试的包必须由解码器自持副本，否则原包释放后读到的是已被复用的内存。
/// </summary>
internal sealed class PendingPacket : IDisposable
{
    private byte[]? _rented;

    /// <summary>压缩数据（自持副本，生命周期与实例一致）。</summary>
    public ReadOnlyMemory<byte> Data { get; }

    /// <summary>呈现时间戳（PTS）。</summary>
    public TimeSpan Timestamp { get; }

    /// <summary>数据包持续时间。</summary>
    public TimeSpan Duration { get; }

    /// <summary>是否关键帧。</summary>
    public bool KeyFrame { get; }

    private PendingPacket(byte[] rented, int length, TimeSpan timestamp, TimeSpan duration, bool keyFrame)
    {
        _rented = rented;
        Data = rented.AsMemory(0, length);
        Timestamp = timestamp;
        Duration = duration;
        KeyFrame = keyFrame;
    }

    /// <summary>从调用方数据包拷出一份独立快照。</summary>
    /// <param name="packet">待解码数据包（仅在调用期间可访问）。</param>
    /// <returns>自持数据的快照实例。</returns>
    public static PendingPacket CopyFrom(MediaPacket packet)
    {
        int length = packet.Data.Length;
        byte[] rented = ArrayPool<byte>.Shared.Rent(length);
        packet.Data.Span.CopyTo(rented);
        return new PendingPacket(rented, length, packet.Timestamp, packet.Duration, packet.KeyFrame);
    }

    /// <summary>归还租借缓冲；重复调用无副作用。</summary>
    public void Dispose()
    {
        byte[]? rented = Interlocked.Exchange(ref _rented, null);
        if (rented is not null) ArrayPool<byte>.Shared.Return(rented);
    }
}
