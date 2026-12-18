namespace LingFan.Media.Backends.OpenHarmony.Interop;

/// <summary>
/// OpenHarmony 媒体错误码（OH_AVErrCode，取值来自 NDK native_averrors.h）。
/// </summary>
internal enum OhosAvErrCode
{
    /// <summary>成功。</summary>
    Ok = 0,

    /// <summary>内存不足（含读样缓冲容量不足）。</summary>
    NoMemory = 1,

    /// <summary>当前状态不允许该操作（如轨道未选中）。</summary>
    OperateNotPermit = 2,

    /// <summary>参数无效。</summary>
    InvalidVal = 3,

    /// <summary>I/O 错误。</summary>
    Io = 4,

    /// <summary>超时。</summary>
    Timeout = 5,

    /// <summary>未知错误。</summary>
    Unknown = 6,

    /// <summary>媒体服务已死亡。</summary>
    ServiceDied = 7,

    /// <summary>状态机非法（如未 Prepare 即 Start）。</summary>
    InvalidState = 8,

    /// <summary>不支持。</summary>
    Unsupport = 9,

    /// <summary>输入数据错误。</summary>
    InputDataError = 10,

    /// <summary>不支持的格式。</summary>
    UnsupportedFormat = 11,

    /// <summary>流信息变更。</summary>
    StreamChanged = 5410005,

    /// <summary>稍后重试（同步查询暂无可用缓冲）。</summary>
    TryAgainLater = 5410006,
}