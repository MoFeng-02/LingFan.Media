using LingFan.Media.Apple.Shared;

namespace LingFan.Media.Backends.Apple.Decoders;

// AppleVideoDecoder 的硬件解码可靠性防护段（部分类，按职责拆分，编译期等价）。
// 抽检硬件解码输出的亮度平面识别空亮度帧（解码器未写入像素的缓冲），丢弃并在本会话回落软件解码；
// 回落需从最近关键帧重建解码状态，故同时缓存当前 GOP 的压缩包。
internal sealed unsafe partial class AppleVideoDecoder
{
    private readonly struct CachedPacket
    {
        public CachedPacket(byte[] data, TimeSpan timestamp, TimeSpan duration, bool keyFrame)
        {
            Data = data;
            Timestamp = timestamp;
            Duration = duration;
            KeyFrame = keyFrame;
        }

        public byte[] Data { get; }
        public TimeSpan Timestamp { get; }
        public TimeSpan Duration { get; }
        public bool KeyFrame { get; }
    }

    // GOP 重放缓存上限；超出后停止缓存，直到下一个关键帧重新开始。
    private const long MaxGopCacheBytes = 32L * 1024 * 1024;

    // 亮度平面抽检的采样步长分母：每维最多抽取约 64 个点。
    private const int LumaSampleGrid = 64;

    private bool _usingHardwareDecoder;
    private bool _softwareFallbackActive;
    private bool _fallbackPending;
    private long _blankFrameCount;
    private TimeSpan _lastDeliveredPts = TimeSpan.MinValue;
    private TimeSpan _lastDeliveredDuration;
    private List<CachedPacket>? _gopPackets = new();
    private long _gopBytes;

    /// <summary>缓存当前 GOP 的压缩包：关键帧重置缓存；仅在硬件解码会话且尚未回落时缓存。</summary>
    /// <param name="data">该包的压缩样本数据（长度前缀 NAL）。</param>
    /// <param name="timestamp">包的呈现时间戳。</param>
    /// <param name="duration">包的时长。</param>
    /// <param name="keyFrame">该包是否为关键帧。</param>
    private void CacheGopPacket(byte[] data, TimeSpan timestamp, TimeSpan duration, bool keyFrame)
    {
        if (!_usingHardwareDecoder) return;
        if (_gopPackets is null)
        {
            if (!keyFrame) return;
            _gopPackets = new List<CachedPacket>();
            _gopBytes = 0;
        }
        if (keyFrame)
        {
            _gopPackets.Clear();
            _gopBytes = 0;
        }
        _gopBytes += data.Length;
        if (_gopBytes > MaxGopCacheBytes)
        {
            _gopPackets = null;
            return;
        }
        _gopPackets.Add(new CachedPacket(data, timestamp, duration, keyFrame));
    }

    /// <summary>重置 GOP 重放缓存与已交付水位（定位复位时调用）。</summary>
    private void ResetGopCache()
    {
        _gopPackets = _usingHardwareDecoder && !_softwareFallbackActive ? new List<CachedPacket>() : null;
        _gopBytes = 0;
        _lastDeliveredPts = TimeSpan.MinValue;
        _lastDeliveredDuration = TimeSpan.Zero;
        _fallbackPending = false;
    }

    /// <summary>判定解码输出是否为亮度平面全零的空帧（仅对视频范围 NV12 生效）。</summary>
    /// <remarks>视频范围格式的有效亮度下限为 16，整场亮度全零只可能来自未写入像素的空缓冲。</remarks>
    /// <param name="imageBuffer">解码输出的 CVPixelBufferRef（借入引用）。</param>
    private static bool IsBlankLumaFrame(nint imageBuffer)
    {
        if (AppleRuntime.CVPixelBufferGetPixelFormatType(imageBuffer) != AppleRuntime.kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange)
            return false;
        nuint lockFlags = (nuint)AppleRuntime.kCVPixelBufferLock_ReadOnly;
        if (AppleRuntime.CVPixelBufferLockBaseAddress(imageBuffer, lockFlags) != AppleRuntime.noErr)
            return false;
        try
        {
            int w = (int)AppleRuntime.CVPixelBufferGetWidth(imageBuffer);
            int h = (int)AppleRuntime.CVPixelBufferGetHeight(imageBuffer);
            int stride = (int)AppleRuntime.CVPixelBufferGetBytesPerRowOfPlane(imageBuffer, 0);
            nint baseAddr = AppleRuntime.CVPixelBufferGetBaseAddressOfPlane(imageBuffer, 0);
            if (baseAddr == nint.Zero || w <= 0 || h <= 0) return false;
            int stepY = Math.Max(1, h / LumaSampleGrid);
            int stepX = Math.Max(1, w / LumaSampleGrid);
            byte* p = (byte*)baseAddr;
            for (int y = 0; y < h; y += stepY)
                for (int x = 0; x < w; x += stepX)
                    if (p[y * stride + x] != 0) return false;
            return true;
        }
        finally
        {
            AppleRuntime.CVPixelBufferUnlockBaseAddress(imageBuffer, lockFlags);
        }
    }

    /// <summary>硬件解码会话出现空亮度帧后，在本会话内切换到软件解码并从当前 GOP 起点重放。</summary>
    /// <remarks>GOP 缓存缺失时无法在 GOP 中途重建参考帧，继续丢弃空帧并在后续关键帧重新具备回落条件时再切换。</remarks>
    private void ApplySoftwareFallback()
    {
        _fallbackPending = false;
        if (_softwareFallbackActive || !_usingHardwareDecoder) return;

        var replay = _gopPackets;
        if (replay is null || replay.Count == 0)
        {
            _logger.LogWarning("[APPLE-VID] 硬件解码输出空亮度帧，但当前 GOP 超出重放缓存上限，继续丢弃空帧等待下一个关键帧。");
            return;
        }

        _logger.LogWarning(
            "[APPLE-VID] 硬件解码输出空亮度帧（累计 {Blank} 帧），本会话回落软件解码并从当前 GOP 起点重放 {Count} 帧。",
            _blankFrameCount, replay.Count);

        // 先切换并失效旧会话，待旧回调全部结束后再丢弃其尚未交付的帧与重排缓冲。
        _softwareFallbackActive = true;
        ReplaceSession(softwareOnly: true);

        // 按已交付水位从关键帧重放重建同一段呈现序。
        while (_pendingFrames.Count > 0) _pendingFrames.Dequeue().Dispose();
        ClearReorder();
        _lastReleasedPts = _lastDeliveredPts;
        _lastReleasedDuration = _lastDeliveredDuration;
        _gopPackets = null;
        _gopBytes = 0;

        for (int i = 0; i < replay.Count; i++)
        {
            var p = replay[i];
            DecodeBytesCore(p.Data, p.Timestamp, p.Duration, p.KeyFrame);
        }
    }
}
