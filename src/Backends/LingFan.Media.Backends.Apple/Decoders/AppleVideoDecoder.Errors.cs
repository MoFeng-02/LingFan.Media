using System.Runtime.ExceptionServices;

namespace LingFan.Media.Backends.Apple.Decoders;

/// <summary>
/// 解码错误记录分部：原生回调内不抛托管异常，首个错误存入实例并由解码/冲刷调用重新抛出。
/// </summary>
internal sealed partial class AppleVideoDecoder
{
    /// <summary>记录首个解码错误；已有错误时保留首个，避免重复包装。</summary>
    /// <param name="error">待记录异常（消息不含本机路径或凭据）。</param>
    private void RecordDecodeError(Exception error)
    {
        var captured = ExceptionDispatchInfo.Capture(error);
        if (Interlocked.CompareExchange(ref _decodeError, captured, null) is null)
            _logger.LogError(error, "[APPLE-VID] VideoToolbox 解码失败，已记录并将重新抛出。");
    }

    /// <summary>记录并抛出首个解码错误；若已有错误则抛出先记录的那个。</summary>
    /// <param name="error">本次失败构造的异常。</param>
    private void ThrowOrRecordDecodeError(Exception error)
    {
        RecordDecodeError(error);
        Volatile.Read(ref _decodeError)?.Throw();
    }

    /// <summary>若已记录解码错误则按原始堆栈重新抛出。</summary>
    private void ThrowIfDecodeError()
    {
        Volatile.Read(ref _decodeError)?.Throw();
    }
}
