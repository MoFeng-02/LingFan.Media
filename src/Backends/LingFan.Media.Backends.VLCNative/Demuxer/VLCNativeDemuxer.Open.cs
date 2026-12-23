using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace LingFan.Media.Backends.VLCNative.Demuxer;

// VLCNativeDemuxer 的 打开与读段（OpenAsync/StartPlayback/ReadPacketAsync/SeekAsync）（部分类，由 VLCNativeDemuxer.cs 按职责拆分，编译期等价）。
internal sealed partial class VLCNativeDemuxer
{
    /// <inheritdoc/>
    public async Task OpenAsync(IMediaStream stream, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ObjectDisposedException.ThrowIf(_disposed, this);

        ct.ThrowIfCancellationRequested();

        nint instance = _backend.Instance.Handle;

        // 地址式打开优先（location 打开比 imem 内存源更可靠），但网络地址除外：
        // 交给 VLC 会由它自行解析与建连，绕过受管链路的 SSRF 钉扎，
        // 故网络源改走 imem 读本库已按校验目标建好的连接。
        string? location = stream.Location;
        Uri? locationUri = location is null ? null
            : (Uri.TryCreate(location, UriKind.Absolute, out var parsed) ? parsed : null);
        bool isHttpLocation = locationUri is { Scheme: "http" or "https" };

        if (!string.IsNullOrEmpty(location) && !isHttpLocation)
        {
            _sourceStream = stream;
            // 关键：libvlc_media_new_location 要求合法 MRL（file:///...、http://...），
            // 裸 Windows 盘符路径会被 VLC 拒开（"unable to open the MRL"）。
            // 本地文件系统路径必须走 libvlc_media_new_path，由 VLC 内部转 MRL；
            // 仅当 location 是格式良好的 URL（rtsp/mms/file:// 等）才用 new_location。
            bool isWellFormedUrl = locationUri is not null && locationUri.IsWellFormedOriginalString();
            _media = isWellFormedUrl
                ? LibVlcNative.libvlc_media_new_location(instance, location)
                : LibVlcNative.libvlc_media_new_path(instance, location);
        }
        else
        {
            // 受管流（网络源与无地址内存/透传流）：imem 回调内同步读流，必须预建连。
            await stream.ConnectAsync(ct).ConfigureAwait(false);
            _mediaInput = new VLCNativeMediaStreamInput(stream);
            _media = _mediaInput.CreateMedia(instance);
        }

        if (_media == IntPtr.Zero)
            throw new InvalidOperationException($"libvlc_media_new_* 失败: {LibVlcInstance.LastErrorMessage() ?? "unknown"}");

        // 强制 amem 音频输出为 S16N（小端 16 位交织 PCM）：使得 OnAudioSetup 写死的 2 字节/样本、
        // SampleFormat.S16 假设恒成立，消除 VLC 某些源以 FL32 交付导致的音质失真与主时钟漂移。
        LibVlcNative.libvlc_media_add_option(_media, ":amem-format=s16l");

        // 解析媒体（轮询 parsed_status，而非依赖单次解析完成事件）
        int parseRc = LibVlcNative.libvlc_media_parse_with_options(
            _media, LibVlcTypes.ParseLocal | LibVlcTypes.FetchLocal, -1);
        if (parseRc != 0)
            _logger.LogWarning("libvlc_media_parse_with_options 返回 {Rc}", parseRc);

        int status = LibVlcTypes.ParsedStatusNone;
        for (int i = 0; i < 250; i++) // 上限 ~5s
        {
            status = LibVlcNative.libvlc_media_get_parsed_status(_media);
            if (status is LibVlcTypes.ParsedStatusDone or LibVlcTypes.ParsedStatusFailed or LibVlcTypes.ParsedStatusTimeout)
                break;
            await Task.Delay(20, ct).ConfigureAwait(false);
        }

        if (status != LibVlcTypes.ParsedStatusDone)
            _logger.LogWarning("VLC 媒体解析未完成（status={Status}），轨道/时长可能不完整", status);

        _metadata = ParseMetadata(_media);

        // 固定轨道索引标签：视频=0，音频=1。播放前 tracks_get 常漏列视频轨，
        // 存在性以格式回调为准（见 BuildTracksAfterPlayback）；索引仅作包标签。
        _videoTrackIndex = 0;
        _audioTrackIndex = 1;

        // 默认 30fps 合成步长；播放后按真实视频轨帧率修正（避免首段帧 PTS 全 0）。
        _videoFrameDurationTicks = (long)(TimeSpan.TicksPerSecond / 30.0);

        // 伪异步：libvlc_media_player_play 为同步原生调用，Task.Run 仅卸载到线程池避免阻塞调用线程。
        // 视频/音频回调<b>无条件注册</b>——只要存在对应轨，VLC 即经回调交付解码帧。
        await Task.Run(() => StartPlayback(instance), ct).ConfigureAwait(false);

        // 等待 media player 进入 playing 并触发格式协商回调（OnVideoFormat/OnAudioSetup）。
        // 此后 tracks_get 才完整列出视频轨（含正确 codec/帧率），用于补全 Tracks 元数据。
        await Task.Delay(600, ct).ConfigureAwait(false);

        _tracks = BuildTracksAfterPlayback(_media);

        // 计算单帧时长（ticks），供 OnVideoUnlock 合成单调递增的真实视频 PTS（CFR 近似）。
        // 优先采用播放后重取到的视频轨帧率。
        double fps = 30.0;
        foreach (var t in _tracks)
        {
            if (t.Type == TrackType.Video && t.VideoInfo != null && t.VideoInfo.FrameRate > 0)
            {
                fps = t.VideoInfo.FrameRate;
                break;
            }
        }
        _videoFrameDurationTicks = (long)(TimeSpan.TicksPerSecond / fps);

        _opened = true;
        _logger.LogInformation("VLC Native 打开成功: {TrackCount} 条轨道, 时长 {Duration}",
            _tracks.Count, _metadata.Duration);
    }

    private void StartPlayback(nint instance)
    {
        _mediaPlayer = LibVlcNative.libvlc_media_player_new(instance);
        if (_mediaPlayer == IntPtr.Zero)
            throw new InvalidOperationException($"libvlc_media_player_new 失败: {LibVlcInstance.LastErrorMessage() ?? "unknown"}");
        LibVlcNative.libvlc_media_player_set_media(_mediaPlayer, _media);

        // 订阅播放结束/错误事件：VOD 自然 EOS 必须转为帧通道完成，否则 ReadPacketAsync 永久等待；
        // EncounteredError 另登记错误状态，由 ReadPacketAsync 抛出异常。
        AttachPlayerEvents(_mediaPlayer);

        // 无条件注册视频/音频内存回调：索引已固定（视频=0/音频=1），
        // 回调仅在存在对应轨时由 VLC 触发；缺失对应轨时回调不触发，零副作用。
        LibVlcNative.libvlc_video_set_format_callbacks(
            _mediaPlayer,
            Marshal.GetFunctionPointerForDelegate(_videoFormatCb),
            Marshal.GetFunctionPointerForDelegate(_videoCleanupCb));
        LibVlcNative.libvlc_video_set_callbacks(
            _mediaPlayer,
            Marshal.GetFunctionPointerForDelegate(_videoLockCb),
            Marshal.GetFunctionPointerForDelegate(_videoUnlockCb),
            Marshal.GetFunctionPointerForDelegate(_videoDisplayCb),
            IntPtr.Zero);

        LibVlcNative.libvlc_audio_set_format_callbacks(
            _mediaPlayer,
            Marshal.GetFunctionPointerForDelegate(_audioSetupCb),
            Marshal.GetFunctionPointerForDelegate(_audioCleanupCb));
        LibVlcNative.libvlc_audio_set_callbacks(
            _mediaPlayer,
            Marshal.GetFunctionPointerForDelegate(_audioPlayCb),
            Marshal.GetFunctionPointerForDelegate(_audioPauseCb),
            Marshal.GetFunctionPointerForDelegate(_audioResumeCb),
            Marshal.GetFunctionPointerForDelegate(_audioFlushCb),
            Marshal.GetFunctionPointerForDelegate(_audioDrainCb),
            IntPtr.Zero);

        int playRc = LibVlcNative.libvlc_media_player_play(_mediaPlayer);
        if (playRc < 0)
            throw new InvalidOperationException($"libvlc_media_player_play 失败: {LibVlcInstance.LastErrorMessage() ?? "unknown"}");
    }

    /// <inheritdoc/>
    public async ValueTask<MediaPacket?> ReadPacketAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);
        if (!_opened)
            throw new InvalidOperationException("解封装器尚未打开");

        ct.ThrowIfCancellationRequested();

        // 合并两独立通道：优先音频（通道满时由释放线程背压等待，不静默丢弃），两者皆空则等待任一可读。
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);

            if (_audioChannel.Reader.TryRead(out var ap))
                return ap;
            if (_videoChannel.Reader.TryRead(out var vp))
                return vp;

            if (_audioChannel.Reader.Completion.IsCompleted && _videoChannel.Reader.Completion.IsCompleted)
            {
                // 通道已排空且完成：登记过播放错误则抛出带上下文的异常，让上层经读取故障链路进入 Error；
                // 正常 EndReached 仍以 null 表示流结束。
                if ((Volatile.Read(ref _terminationState) & TerminationError) != 0)
                    throw new InvalidOperationException("VLC 播放器报告播放错误（EncounteredError），读取链路已终止。");
                return null;
            }

            var audioWait = _audioChannel.Reader.WaitToReadAsync(ct).AsTask();
            var videoWait = _videoChannel.Reader.WaitToReadAsync(ct).AsTask();
            await Task.WhenAny(audioWait, videoWait).ConfigureAwait(false);
            // WhenAny 不传播子任务异常：取消令牌触发时须显式抛出 OCE，不能落回循环末尾当正常结束。
            ct.ThrowIfCancellationRequested();
        }
    }

    /// <inheritdoc/>
    public async Task<bool> SeekAsync(TimeSpan position, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_opened || _mediaPlayer == IntPtr.Zero)
            throw new InvalidOperationException("解封装器尚未打开");

        ct.ThrowIfCancellationRequested();

        // 伪异步：libvlc_media_player_set_time 为同步原生调用，Task.Run 仅卸载到线程池。
        return await Task.Run(() =>
        {
            // 时间轴重定位：先置基准再 set_time，使 seek 后新帧接在正确时间轴上（flush 触发新帧回调）。
            // 结束或出错后的回跳重播：清除终止/错误状态并把已完成的帧通道换新，回跳后的回调才能重新写包。
            // 先与音频释放线程互斥并停掉它，避免旧时间轴残留的抖动缓冲写入新通道或迟到完成新通道。
            bool wasTerminated;
            lock (_audioReleaseLock)
            {
                StopAudioReleaseLocked();
                wasTerminated = PrepareChannelsForSeek();
            }
            _ptsBaseTicks = position.Ticks;
            _videoPtsAnchorStarted = false;
            _audioSampleCounter = 0;
            RestartAudioRelease(); // 重置音频释放实时速率锚点，避免 seek 后 PTS 时序错位
            if (wasTerminated)
            {
                // libvlc 到达末尾或出错后 play 不会自动复播：先 stop 退出结束/错误态，再 set_time 定位并重新起播。
                LibVlcNative.libvlc_media_player_stop(_mediaPlayer);
                LibVlcNative.libvlc_media_player_set_time(_mediaPlayer, (long)position.TotalMilliseconds);
                int playRc = LibVlcNative.libvlc_media_player_play(_mediaPlayer);
                if (playRc < 0)
                    throw new InvalidOperationException($"libvlc_media_player_play 失败（回跳重播）: {LibVlcInstance.LastErrorMessage() ?? "unknown"}");
            }
            else
            {
                LibVlcNative.libvlc_media_player_set_time(_mediaPlayer, (long)position.TotalMilliseconds);
            }
            return true;
        }, ct).ConfigureAwait(false);
    }
}
