using System.Runtime.Versioning;
using LingFan.Media.Backends.MediaFoundation.Concurrency;
using LingFan.Media.Backends.MediaFoundation.Interop;

namespace LingFan.Media.Backends.MediaFoundation.Demuxer;

// MFDemuxer 的打开职责段：OpenAsync 混合异步（stream.ConnectAsync 真异步 + Task.Run(OpenCore) 伪异步卸载）。
// 分部文件成员与主文件字段共享同一实例状态（partial 类，编译期等价）。
[SupportedOSPlatform("windows")]
internal sealed partial class MFDemuxer
{
// OpenCore 完成 MFCreateSourceReaderFromURL、轨道解析（ParseTracks）、流协商与时长探测；
// 依赖 Diagnostics/StreamConfig/Duration/Tracks 分部的私有方法。
    /// <inheritdoc/>
    /// <remarks>
    /// 伪异步：<c>await Task.Run(OpenCore)</c>（MFCreateSourceReaderFromURL + 轨道解析为同步 COM 调用）。
    /// 流本身不被读取（MF 按地址经自身网络栈打开），故无预建连；SSRF 校验已在流工厂创建时完成。
    /// </remarks>
    public async Task OpenAsync(IMediaStream stream, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ObjectDisposedException.ThrowIf(_disposed, this);

        // 关闭是**不可逆**的（gate 一旦 BeginClose 便永久关闸，见 NativeCallGate 关闭不变量）。
        // 若允许在已关闭实例上重开，OpenCore 的 TryEnter 会失败 则 出现「_opened=true 但 _sourceReader==Zero」的半开状态。
        // Session 级对象按约定为 Transient（MediaPlayer.OpenAsync 内新建），故此处直接快速失败而非静默降级。
        if (Volatile.Read(ref _closeStarted) != 0)
            throw new InvalidOperationException("该 MFDemuxer 实例已关闭，不可重复打开；请新建实例。");

        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "MediaFoundation 后端仅支持 Windows。请使用 FFmpeg 或 VLC 作为跨平台后端。");
        }

        ct.ThrowIfCancellationRequested();
        _stream = stream;

        // 从 IMediaStream 获取 URL（文件路径或网络 URL）
        _url = ExtractUrl(stream);

        if (string.IsNullOrEmpty(_url))
        {
            throw new NotSupportedException(
                "MediaFoundation 后端当前仅支持 URL/文件路径源。对于流式输入，请使用 FFmpeg 后端。");
        }

        // 网络地址交给 MF 会由它自行解析与建连，绕过受管链路的 SSRF 钉扎；
        // 网络源改用受管字节流：先由本库按已校验目标建连，再把流交给 SourceReader 读取。
        if (IsHttpUrl(_url))
        {
            await stream.ConnectAsync(ct).ConfigureAwait(false);
            _managedByteStream = new MfManagedByteStream(stream);
        }

        // 伪异步：MFCreateSourceReaderFromURL + 轨道解析为同步 COM 调用。
        // 全部 SourceReader COM 调用钉在专用单线程（SingleThreadTaskScheduler），避免跨线程池线程访问
        // IMFSourceReader 触发原生堆损坏（COR_E_EXECUTIONENGINE，非确定性崩溃）。
        // 持本地引用后再发布到字段。并发的 Close 可能在下面 await 期间跑完整套关闭协议，
        // 其 ReleaseNativeResources 会把 _readerScheduler 置 null；届时 catch 里的 CloseSync 又因
        // _closeStarted 已置位而空转 则 本方法刚创建的调度器无人关闭 则 后台线程 + 队列泄漏。
        var scheduler = new SingleThreadTaskScheduler("MFDemuxer-Reader");
        var factory = new TaskFactory(scheduler);
        _readerScheduler = scheduler;
        _readerFactory = factory;
        try
        {
            await factory.StartNew(() => OpenCore(_url!, ct), ct).ConfigureAwait(false);
            _opened = true;
        }
        catch
        {
            // OpenCore 可能已在创建 _sourceReader 后抛异常（如 ParseTracks 失败）。
            // 仅 Dispose 调度器会泄漏 _sourceReader，故走两阶段关闭协议：此时无在途原生调用，
            // drain 立即可成功，_sourceReader 被安全释放。
            CloseSync();

            // 兜底：CloseSync 若因他线程已发起关闭而空转，本地 scheduler 不会被关闭。
            // 用**零超时**——只做 CompleteAdding（足以让后台线程排空并自行退出），不在 async 链路上引入
            // 任何同步阻塞；Shutdown 内部 Interlocked 幂等，与 CloseSync 中的调用重复无副作用。
            //
            // COM 单元不变量守卫：仅在**未走泄漏路径**时才兜底关闭。放行专用线程退出即放行其
            // CoUninitialize，会拆掉泄漏中的 COM 指针所属单元、卸载其 in-proc server 则 泄漏保护失效。
            if (!_leakedOnClose)
                scheduler.Shutdown(TimeSpan.Zero);
            throw;
        }

        _logger.LogInformation("MediaFoundation 打开成功: {TrackCount} 条轨道, 时长 {Duration}",
            _tracks.Count, _metadata.Duration);
    }

    /// <summary>
    /// OpenAsync 的同步核心逻辑。在 Task.Run 线程上执行（伪异步）。
    /// </summary>
    private void OpenCore(string url, CancellationToken ct)
    {
        // 整个 OpenCore 处于 gate 内，使 _sourceReader/_readSample 的建立受关闭协议保护。
        // 关闸期进入失败必须**显式抛出**（而非静默 return）：静默返回会让 OpenAsync 把 _opened 置 true，
        // 却没有 _sourceReader 则 半开状态。抛出后由 OpenAsync 的 catch 走 CloseSync 并向上传播。
        if (!_readerGate.TryEnter())
            throw new InvalidOperationException("MFDemuxer 正在关闭，无法打开媒体源。");
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            ct.ThrowIfCancellationRequested();

            // 在**任何** MF 原生调用之前取得平台引用，且与 ReleaseNativeResources 中的
            // MFPlatform.Shutdown 严格配对（泄漏路径 LeakNativeResources 刻意不递减）。
            // 幂等守卫：即便调用方违约重复 OpenAsync，也只 +1，避免计数被多加后再也归不了 0。
            if (!_mfStartupAcquired)
            {
                MFPlatform.Startup();
                _mfStartupAcquired = true;
            }

            // 把 IMFDXGIDeviceManager 挂到 SourceReader 的创建属性上
            // SourceReader 拿到管理器后会自行完成「选硬件 MFT -> 发 MFT_MESSAGE_SET_D3D_MANAGER ->
            // 分配 DXGI 输出表面池」的全套编排（这正是直连 MFT 时会静默回落软件的那一段）。
            // 失败语义：任何一步不成都返回 IntPtr.Zero，等价「无属性」创建 则 压缩裸流 + MFVideoDecoder 自解码。
            IntPtr readerAttributes = TryCreateHardwareReaderAttributes(out bool hardwareRequested);
            _hardwareReaderRequested = hardwareRequested;

            int hr;
            IntPtr readerPtr;
            try
            {
                hr = _managedByteStream != null
                    ? MFInterop.MFCreateSourceReaderFromByteStream(_managedByteStream.ComObject, readerAttributes, out readerPtr)
                    : MFInterop.MFCreateSourceReaderFromURL(url, readerAttributes, out readerPtr);
            }
            finally
            {
                // COM 配对：属性 store 的内容在创建时已被 SourceReader 复制（IUnknown 项自行 AddRef），
                // 本类持有的这一份引用用完即释放；管理器本体的生命周期归 MfDxgiDeviceManagerProvider。
                if (readerAttributes != IntPtr.Zero) Marshal.Release(readerAttributes);
            }
            if (hr < 0 || readerPtr == IntPtr.Zero)
            {
                string via = _managedByteStream != null ? "MFCreateSourceReaderFromByteStream" : "MFCreateSourceReaderFromURL";
                throw new InvalidOperationException($"{via} 失败: HRESULT=0x{hr:X8}");
            }
            _sourceReader = readerPtr;
            // 热路径缓存 ReadSample vtable 委托（绝对槽 9 -> index 6；mfreadwrite.idl 顺序：
            // GetStreamSelection=3, SetStreamSelection=4, GetNativeMediaType=5, GetCurrentMediaType=6,
            // SetCurrentMediaType=7, SetCurrentPosition=8, ReadSample=9, Flush=10, GetServiceForStream=11, GetPresentationAttribute=12）
            _readSample = MfVTable.Get<IMFSourceReader_ReadSample>(_sourceReader, 6);
            _logger.LogInformation("[OPEN-DIAG] 创建 SourceReader+缓存vtable 耗时 {Ms}ms", sw.ElapsedMilliseconds);
            sw.Restart();

            // 实查容器时长：MF 不自动填时长，须从 presentation descriptor 取 MF_PD_DURATION。
            // 硬编码 TimeSpan.Zero 会使 player.Duration 恒 0，基于时长的完成判定会假完成。
            var duration = QueryContainerDuration(_sourceReader);

            // 解析轨道（携带容器时长，供各轨 VideoInfo/AudioInfo.Duration 与容器保持一致）
            _tracks = ParseTracks(_sourceReader, duration);
            _logger.LogInformation("[OPEN-DIAG] ParseTracks(含音频PCM协商/AAC激活) 耗时 {Ms}ms", sw.ElapsedMilliseconds);
            sw.Restart();

            // 选择所有流（让 SourceReader 输出所有轨道的采样）；SetStreamSelection = 槽 4 -> index 1
            foreach (var track in _tracks)
            {
                hr = MfVTable.Get<IMFSourceReader_SetStreamSelection>(_sourceReader, 1)(_sourceReader, (uint)track.Index, true);
                if (hr < 0)
                {
                    _logger.LogWarning("SetStreamSelection 失败: 流 {Index}, HRESULT=0x{HR:X8}", track.Index, hr);
                }
            }

            // 记录已选流索引，供 ReadPacketCore 逐流交织读取（track.Index == MF 流索引）
            _selectedStreamIndices = _tracks.Select(t => t.Index).ToArray();

            // 兜底：若 presentation descriptor 无 MF_PD_DURATION（少数 MP4/ fragmented 文件会缺失），
            // 推算容器时长。优先「末尾定位探测」（O(log n) 索引跳转 + 读少量末帧，远快于整段排空，
            // 消除 OpenAsync 内同步阻塞导致的启动卡顿）；仅极个别无索引/不可定位源才退化整段排空。
            // 必须在 _selectedStreamIndices 就绪后调用。
            if (duration <= TimeSpan.Zero)
            {
                duration = ProbeDurationByEndSeek(_sourceReader);
                if (duration <= TimeSpan.Zero)
                    duration = ProbeDurationByDraining(_sourceReader);
            }
            _logger.LogInformation("[OPEN-DIAG] 时长探测(末尾定位/整段排空) 耗时 {Ms}ms", sw.ElapsedMilliseconds);
            sw.Restart();

            // 解析元数据（MF 不直接提供标题/艺术家等；时长由 QueryContainerDuration 实查，非硬编码 0）
            _metadata = new MediaMetadata
            {
                Duration = duration,
                ContainerFormat = ContainerFormat.Unknown
            };

            _pendingPackets.Clear();
            _exhaustedStreams.Clear();
        }
        finally { _readerGate.Exit(); }
    }

    /// <summary>MFT_OUTPUT_STREAM_INFO.dwFlags：MFT 自行分配输出 sample（零拷贝必要条件）。</summary>
    private const uint MFT_OUTPUT_STREAM_PROVIDES_SAMPLES = 0x00000100;
}
