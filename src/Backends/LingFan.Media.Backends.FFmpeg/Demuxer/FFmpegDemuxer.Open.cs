using System.IO;
using System.Runtime.InteropServices;
using LingFan.Media.Backends.FFmpeg.Interop;
using LingFan.Media.Backends.FFmpeg.SafeHandles;

namespace LingFan.Media.Backends.FFmpeg.Demuxer;

// FFmpegDemuxer 的打开与读取职责段（部分类，由 FFmpegDemuxer.cs 按职责拆分，编译期等价）。
// OpenCore（avformat_open_input 同步核心）与 ReadPacketAsync 异步壳在此；字段/ctor/其余异步壳在主文件。
internal sealed partial class FFmpegDemuxer
{
    /// <summary>
    /// OpenAsync 的同步核心逻辑。在 Task.Run 线程上执行。
    /// </summary>
    /// <remarks>
    /// <para><b>资源安全</b>：avformat_open_input 失败时会自动释放 AVFormatContext 并将指针置 null。
    /// 因此 SafeHandle 必须在 avformat_open_input 成功后才创建，避免持有悬垂指针（use-after-free）。
    /// AVIO 资源因 AVFMT_FLAG_CUSTOM_IO 不被 avformat_free_context 释放，需手动清理。</para>
    /// </remarks>
    private unsafe void OpenCore(IMediaStream stream, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        // 诊断：在每条原生调用前后打印到 stderr 并 flush，
        // 若进程在原生调用内静默死亡（无托管异常），最后一条 [demux-trace] 即指出崩溃点。
        void Dbg(string s) { try { Console.Error.WriteLine($"  [demux-trace] {s}"); Console.Error.Flush(); } catch { } }

        try
        {
            // 本地真实文件 -> ffmpeg 原生 file 协议；否则自定义 AVIO（内存/网络流）。
            // 规避：自定义 AVIO 需手动写 fmtCtx->pb/flags，当 AutoGen 8.1.0 的 AVFormatContext
            // 布局与 BtbN master 的 avformat-62.dll 漂移时，该写会损坏原生结构体 -> avformat_open_input
            // 内部原生访问违规。本地文件走 file 协议（传真实路径、让 ffmpeg 自分配上下文）彻底规避。
            bool useFileProtocol = stream.Location != null
                && stream.Location.IndexOf("://", StringComparison.Ordinal) < 0
                && File.Exists(stream.Location);

            AVFormatContext* pFmtCtx;
            AVFormatContext* fmtCtx = null;

            if (!useFileProtocol)
            {
                // 1. 分配 AVIO 缓冲区和上下文。
                //    缓冲必须以 av_malloc 分配（avio.h 契约：libavformat 可能经 av_realloc 替换缓冲、
                //    avio_closep 内部以 av_free 归还当前 buffer）——AllocHGlobal 组合在 find_stream_info
                //    的 seekback 重分配路径上会堆损坏。
                byte* avioBuf = (byte*)FF.av_malloc((UIntPtr)AvioBufferSize);
                if (avioBuf == null)
                    throw new InvalidOperationException("av_malloc 失败：AVIO 缓冲区");
                _avioBuffer = (IntPtr)avioBuf;

                // 委托实例已作为字段保持引用，回调通过实例方法访问 _stream
                Dbg("avio_alloc_context 之前");
                AVIOContext* avioCtx = FF.avio_alloc_context(
                    avioBuf, AvioBufferSize,
                    0, // write_flag = 0 (read-only)
                    null, // opaque
                    _readDelegate,
                    null, // write_packet (null = read-only)
                    stream.CanSeek ? _seekDelegate : null);

                if (avioCtx == null)
                    throw new InvalidOperationException("avio_alloc_context 失败：内存不足");
                _avioContext = (IntPtr)avioCtx;
                Dbg("avio_alloc_context OK");

                // 2. 分配 AVFormatContext 并设置自定义 AVIO
                fmtCtx = FF.avformat_alloc_context();

                if (fmtCtx == null)
                    throw new InvalidOperationException("avformat_alloc_context 失败");
                fmtCtx->pb = avioCtx;
                fmtCtx->flags |= FF.AVFMT_FLAG_CUSTOM_IO;
                Dbg("avformat_alloc_context OK");
            }

            if (useFileProtocol)
            {
                // ffmpeg 原生 file 协议：pFmtCtx 传 null 让 ffmpeg 自分配（正确原生布局），
                // 不手动碰 pb/flags，彻底规避结构体布局漂移导致的 AV。
                Dbg($"avformat_open_input（file 协议: {stream.Location}）之前");
                pFmtCtx = null;
                int openRet = FF.avformat_open_input(&pFmtCtx, stream.Location, null, null);
                Dbg($"avformat_open_input 返回 ret={openRet}");
                if (openRet < 0)
                {
                    string errorMsg = GetErrorString(openRet);
                    throw new InvalidOperationException($"avformat_open_input（file 协议）失败: {errorMsg} (code={openRet})");
                }
            }
            else
            {
                // 3. 打开输入（自定义 AVIO，url 传 null）
                pFmtCtx = fmtCtx;
                Dbg("avformat_open_input 之前");
                int openRet = FF.avformat_open_input(&pFmtCtx, null, null, null);
                Dbg($"avformat_open_input 返回 ret={openRet}");
                if (openRet < 0)
                {
                    string errorMsg = GetErrorString(openRet);
                    throw new InvalidOperationException($"avformat_open_input 失败: {errorMsg} (code={openRet})");
                }
            }

            // 成功：创建 SafeHandle（pFmtCtx 由 ffmpeg 分配/重新分配，持有即有效）
            _formatContextHandle = new SafeAVFormatContextHandle((IntPtr)pFmtCtx);
            Dbg("avformat_open_input OK，开始 find_stream_info");

            // 4. 查找流信息
            int ret = FF.avformat_find_stream_info(pFmtCtx, null);
            Dbg($"avformat_find_stream_info 返回 ret={ret}");
            if (ret < 0)
            {
                _logger.LogWarning("avformat_find_stream_info 返回 {Ret}，部分轨道信息可能不可用", ret);
            }

            // 5. 解析轨道
            Dbg("ParseTracks 之前");
            _tracks = ParseTracks(pFmtCtx);
            Dbg($"ParseTracks OK（{_tracks.Count} 条）");

            // 6. 解析元数据
            Dbg("ParseMetadata 之前");
            _metadata = ParseMetadata(pFmtCtx);
            Dbg("ParseMetadata OK");

            _logger.LogInformation("FFmpeg 打开成功: {StreamCount} 条轨道, 时长 {Duration}",
                pFmtCtx->nb_streams, _metadata.Duration);
        }
        catch
        {
            // 清理已分配的资源（顺序：先 AVFormatContext 后 AVIO，避免 use-after-free）：
            // - SafeHandle 仅在 avformat_open_input 成功后创建，失败时为 null，不会悬垂
            // - avformat_open_input 失败时已自动释放 AVFormatContext，无需重复释放
            // - avformat_open_input 之前的失败（avformat_alloc_context 返回 null）无资源需释放
            // - AVIO 缓冲区和上下文需手动清理（因 AVFMT_FLAG_CUSTOM_IO 不会被自动释放）
            _formatContextHandle?.Dispose();
            _formatContextHandle = null;
            CleanupAVIO();
            throw;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// 伪异步：<c>await Task.Run</c> 卸载 av_read_frame（同步 C 调用）到线程池。
    /// av_read_frame 通过 AVIO 回调调用 <see cref="IMediaStream.Read(Span{byte})"/>（同步边界）。
    /// </remarks>
    public async ValueTask<MediaPacket?> ReadPacketAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_opened)
            throw new InvalidOperationException("解封装器尚未打开");

        ct.ThrowIfCancellationRequested();

        // 伪异步：av_read_frame 为同步 C 调用，Task.Run 仅卸载到线程池。
        return await Task.Run(() => ReadPacketCore(ct), ct).ConfigureAwait(false);
    }

}
