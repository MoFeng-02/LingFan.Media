using System.Runtime.Versioning;
using LingFan.Media.Backends.MediaFoundation.Concurrency;
using LingFan.Media.Backends.MediaFoundation.Interop;

namespace LingFan.Media.Backends.MediaFoundation.Demuxer;

// MFDemuxer 的读取与定位职责段：ReadPacketAsync（Task.Run 卸载 ReadPacketCore）与 SeekAsync（Task.Run 卸载 MF seek）。
// 分部文件成员与主文件字段共享同一实例状态（partial 类，编译期等价）。
[SupportedOSPlatform("windows")]
internal sealed partial class MFDemuxer
{
    /// <inheritdoc/>
    /// <remarks>
    /// 伪异步：<c>await Task.Run</c> 卸载 IMFSourceReader.ReadSample（同步 COM 调用）到线程池。
    /// 未来改进：可通过 IMFSourceReaderCallback 异步回调实现真异步 ReadSample。
    /// </remarks>
    public async ValueTask<MediaPacket?> ReadPacketAsync(CancellationToken ct = default)
    {
        // 关闸后任何新读请求立即以 EOS（null）返回，让 BufferManager.ReaderLoopAsync 走正常 Complete() 收尾，
        // 避免把正常关闭变成 ObjectDisposedException / InvalidOperationException 异常路径。
        // 本短路**必须先于**下面的 _disposed / _opened 抛出检查，否则形同虚设。
        // 关闭协议的写入顺序是 BeginClose -> … -> ReleaseNativeResources(_sourceReader=Zero) -> _opened=false，
        // 因此关闭完成后再进来的调用会**确定性**命中「解封装器尚未打开」抛出 InvalidOperationException，
        // 被 BufferManager.ReaderLoopAsync 的兜底 catch 记成 LogError("缓冲管理器读取异常")——
        // 把一次正常关闭伪装成读取故障。Dispose() 路径同理会先命中 _disposed 抛 ObjectDisposedException。
        if (_readerGate.IsClosing || Volatile.Read(ref _closeStarted) != 0) return null;

        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_opened || _sourceReader == IntPtr.Zero)
            throw new InvalidOperationException("解封装器尚未打开");

        ct.ThrowIfCancellationRequested();

        // 必须先取本地快照再用。ReleaseNativeResources 会把 _readerFactory 置 null，
        // 而本方法通过 IsClosing 检查到 StartNew 之间存在窗口（此刻尚未进 gate，drain 可在此期间成功完成）
        // 则 直接 `_readerFactory!` 解引用会 NullReferenceException。快照 + null 短路 则 按 EOS 收尾。
        var factory = _readerFactory;
        if (factory is null) return null;

        // 伪异步：IMFSourceReader.ReadSample 为同步 COM 调用；在专用单线程上执行（见 OpenAsync）。
        // 未来改进：可通过 IMFSourceReaderCallback 异步回调实现真异步 ReadSample。
        // CompleteAdding 后入队会抛 InvalidOperationException/TaskSchedulerException（经 TPL 包装），
        // 此处捕获并同样以 EOS 返回，消除关闭期噪音异常。
        // 异常过滤器**必须**限定在关闸期。否则 OpenCore/ReadPacketCore 内真实的
        // InvalidOperationException（如 vtable 调用失败）会被无声吞成 EOS，故障被伪装成"正常播完"。
        try
        {
            return await factory.StartNew(() => ReadPacketCore(ct), ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException) when (_readerGate.IsClosing) { return null; }
        catch (TaskSchedulerException) when (_readerGate.IsClosing) { return null; }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// 伪异步：<c>await Task.Run</c> 卸载 MF seek 操作到线程池。
    /// </remarks>
    public async Task<bool> SeekAsync(TimeSpan position, CancellationToken ct = default)
    {
        // 与 ReadPacketAsync 同构——关闭期短路必须先于 _disposed / _opened 抛出检查，
        // 否则「关闭后 seek」会抛 InvalidOperationException 而非按约定返回 false。
        if (_readerGate.IsClosing || Volatile.Read(ref _closeStarted) != 0) return false;

        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_opened || _sourceReader == IntPtr.Zero)
            throw new InvalidOperationException("解封装器尚未打开");

        ct.ThrowIfCancellationRequested();

        // 同 ReadPacketAsync，先快照后使用；关闭已完成时 seek 直接失败返回而非 NRE。
        var factory = _readerFactory;
        if (factory is null) return false;

        // 伪异步：MF SourceReader seek 为同步 COM 调用；在专用单线程上执行（见 OpenAsync）。
        try
        {
            return await factory.StartNew(() =>
            {
                // seek lambda 触碰 _sourceReader 与 _pendingPackets，须处于 gate 内。
                if (!_readerGate.TryEnter()) return false;
                try
                {
                    // IMFSourceReader::SetCurrentPosition（绝对槽 8 -> slotIndex 5，槽位表已核验）。
                    // guidTimeFormat = GUID_NULL -> varPosition 为 100ns 单位（VT_I8）；
                    // SourceReader 会定位到 小于等于 目标位置的最近关键帧起读。
                    Guid timeFormat = Guid.Empty;
                    var pos = new MfPropVariant { vt = MfPropVariant.VT_I8, hVal = position.Ticks };
                    var setPosition = MfVTable.Get<IMFSourceReader_SetCurrentPosition>(_sourceReader, 5);
                    int hr = setPosition(_sourceReader, ref timeFormat, ref pos);
                    if (hr < 0)
                    {
                        _logger.LogWarning("MF Seek 失败: {Position}, HRESULT=0x{HR:X8}", position, hr);
                        return false;
                    }

                    // seek 后 lookahead 缓存全部失效：释放未投递的数据包并重置 EOS 标记
                    foreach (var pkt in _pendingPackets.Values)
                        pkt.Dispose();
                    _pendingPackets.Clear();
                    _exhaustedStreams.Clear();

                    _logger.LogDebug("MF Seek 到 {Position}", position);
                    return true;
                }
                finally { _readerGate.Exit(); }
            }, ct).ConfigureAwait(false);
        }
        // 与 ReadPacketAsync 同构——仅在关闸期把入队失败视为"seek 无效"，
        // 非关闭期的同类异常必须继续上抛，不得伪装成 seek 失败。
        catch (InvalidOperationException) when (_readerGate.IsClosing) { return false; }
        catch (TaskSchedulerException) when (_readerGate.IsClosing) { return false; }
    }

}
