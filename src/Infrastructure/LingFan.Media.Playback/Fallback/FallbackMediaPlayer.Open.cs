using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Playback;

/// <summary>
/// 回退包装播放器的打开职责段（部分类，按职责拆分，编译期等价）。
/// </summary>
public sealed partial class FallbackMediaPlayer
{
    /// <inheritdoc />
    public async Task OpenAsync(IMediaSource source, CancellationToken ct = default)
    {
        bool entered = false;
        try
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _inFlightOpens++;
                entered = true;
            }

            await _openLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                lock (_gate)
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    _openFailure = null;   // 新一次打开意图：清除上次失败终态
                }
                await OpenCoreAsync(source, ct).ConfigureAwait(false);
            }
            finally
            {
                _openLock.Release();
            }
        }
        finally
        {
            if (entered)
                ExitOpen();
        }
    }

    /// <summary>Open 调用退出登记；在途调用归零时唤醒等待收尾的 DisposeAsync。</summary>
    private void ExitOpen()
    {
        lock (_gate)
        {
            _inFlightOpens--;
            if (_inFlightOpens == 0)
            {
                var drained = _opensDrained;
                _opensDrained = null;
                drained?.TrySetResult();
            }
        }
    }

    /// <summary>在 <c>_openLock</c> 内执行的打开主体：换源释放、格式探测、回退尝试与提交。</summary>
    private async Task OpenCoreAsync(IMediaSource source, CancellationToken ct)
    {
        var key = source.Identifier;

        // 换源先退休旧会话，等待其已进入的公共操作完成，再销毁旧后端。
        ActiveOperations? previous;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            previous = _activeOperations;
            if (previous is not null)
            {
                DetachEventsFrom(previous.Player);
                _active = null;
                _activeOperations = null;
                previous.Retire();
            }
        }
        if (previous is not null)
        {
            await previous.Drained.ConfigureAwait(false);
            try { await previous.Player.DisposeAsync().ConfigureAwait(false); }
            catch { /* 清理异常不掩盖本次打开意图 */ }
        }
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        // 格式记忆：Open 前轻量探测 (容器, 视频编码)，用于提前命中格式级缓存，跳过已知坏后端
        // 仅本地文件做探测（网络流不预先建连、且探测会浪费一次 HTTP；不可 Seek 流探测器自行返回 Unknown）。
        // 探测失败或编码未知均无害：退回全试回退，且成功后仍会写入真实格式 key。
        ContainerFormat detectedContainer = ContainerFormat.Unknown;
        VideoCodec detectedVideo = VideoCodec.Unknown;
        if (source.Type == MediaSourceType.File && _owner._streamFactory is not null && _owner._formatDetector is not null)
        {
            IMediaStream? probe = null;
            try
            {
                probe = await _owner._streamFactory.CreateAsync(source, ct).ConfigureAwait(false);
                var profile = _owner._formatDetector.DetectProfile(probe);   // 内部已 Seek 回退
                detectedContainer = profile.Container;
                detectedVideo = profile.Video;
            }
            catch (OperationCanceledException) { throw; }
            catch { /* 探测失败 -> 退回全试，不阻断播放 */ }
            finally { if (probe is not null) { try { probe.Close(); } catch { } } }
        }
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        var backends = _owner.Backends;
        if (backends.Count == 0)
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            throw new MediaBackendUnsupportedException(key);
        }

        // 决定回退起点
        // 优先级：首选后端（宿主配置）> 格式级记忆（同 (容器, 视频编码) 上次命中）> 文件级记忆（同一文件上次命中）> 从 0 顺序试。
        // 四种都会环绕尝试其余后端，故任一记忆或偏好失效时仍能落到可用后端。
        int start = 0;
        int preferred = _owner.PreferredIndex;
        if (preferred >= 0)
        {
            start = preferred;
        }
        else if (detectedContainer != ContainerFormat.Unknown && detectedVideo != VideoCodec.Unknown
            && _owner.FormatCache.TryGetValue(new FormatKey(detectedContainer, detectedVideo), out var fmtHit)
            && fmtHit >= 0 && fmtHit < backends.Count)
        {
            start = fmtHit;
        }
        else if (_owner.Cache.TryGetValue(key, out var cached) && cached >= 0 && cached < backends.Count)
        {
            start = cached;
        }

        for (int k = 0; k < backends.Count; k++)
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            int i = (start + k) % backends.Count;
            var g = backends[i];
            IMediaPlayer? inner = null;
            try
            {
                // 用命中的 factory 接口组建 Session（lookup->instance，经核心 composer）。
                inner = _owner.Create(g.Demuxer, g.VideoDecoder, g.AudioDecoder, g.SubtitleDecoder);
                await inner.OpenAsync(source, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 尊重取消：先释放本次已创建的 inner（避免原生资源泄漏），再原样上抛，不回退。
                await DisposeCandidateAsync(inner).ConfigureAwait(false);
                ObjectDisposedException.ThrowIf(IsDisposed, this);
                throw;
            }
            catch (Exception ex)
            {
                await DisposeCandidateAsync(inner).ConfigureAwait(false);   // NativeCallGate 兜底清理原生资源
                ObjectDisposedException.ThrowIf(IsDisposed, this);
                _logger?.LogWarning(ex, "[Playback] 后端 {Backend} 无法打开 {Source}，回退下一顺位", g.Name, key);
                continue;
            }

            // 格式记忆：用会话真实视频编码（探测可能不准）写精确 key，
            // 确保 mp4/H264 与 mp4/H265 各自独立记忆、互不污染；webm/VP9 等回退结果同样被记住。
            var realVideo = detectedVideo;
            try
            {
                var videoTrack = inner.Session?.VideoTracks.FirstOrDefault(t => t.Type == TrackType.Video);
                if (videoTrack?.VideoCodec is VideoCodec rv && rv != VideoCodec.Unknown)
                    realVideo = rv;
            }
            catch { /* 读轨道失败不阻断记忆写入 */ }

            // 本地设置回灌、事件订阅与活动位发布在同一临界区内完成：
            // 已释放实例不得接线事件或写回 _active；任何一步失败都释放本次候选并继续回退。
            bool disposedWhileOpening = false;
            Exception? commitError = null;
            lock (_gate)
            {
                if (_disposed)
                {
                    disposedWhileOpening = true;
                }
                else
                {
                    try
                    {
                        ApplyLocalSettings(inner);
                        AttachEvents(inner);
                        _active = inner;
                        _activeOperations = new ActiveOperations(inner);
                        _openFailure = null;
                    }
                    catch (Exception ex)
                    {
                        DetachEventsFrom(inner);
                        commitError = ex;
                    }
                }
            }

            if (disposedWhileOpening)
            {
                await DisposeCandidateAsync(inner).ConfigureAwait(false);
                throw new ObjectDisposedException(GetType().FullName);
            }
            if (commitError is not null)
            {
                _logger?.LogWarning(commitError, "[Playback] 后端 {Backend} 无法打开 {Source}，回退下一顺位", g.Name, key);
                await DisposeCandidateAsync(inner).ConfigureAwait(false);
                continue;
            }

            if (detectedContainer != ContainerFormat.Unknown && realVideo != VideoCodec.Unknown)
                _owner.FormatCache[new FormatKey(detectedContainer, realVideo)] = i;
            _owner.Cache[key] = i;          // 单次标记 -> 后续同样源直接命中
            _logger?.LogInformation("[Playback] 已用后端 {Backend} 打开 {Source}（格式 {Container}/{Video}）", g.Name, key, detectedContainer, realVideo);
            return;
        }

        // 全部后端失败：显式失败不静默。登记终态错误（State 报 Error），补发 ErrorOccurred
        // 后抛出——调用方无论走事件还是异常路径都能感知打开失败，不会误认为已就绪。
        var failure = new MediaErrorEventArgs(
            MediaErrorCode.SourceOpenFailed, "没有已注册的后端能够打开该媒体源",
            new MediaBackendUnsupportedException(key), isFatal: true);
        bool disposedAtEnd = false;
        lock (_gate)
        {
            if (_disposed)
                disposedAtEnd = true;
            else
                _openFailure = failure;
        }
        if (disposedAtEnd)
            throw new ObjectDisposedException(GetType().FullName);
        try { ErrorOccurred(this, failure); }
        catch (Exception handlerEx)
        {
            _logger?.LogError(handlerEx, "[Playback] 打开失败事件处理异常（已吞除，不影响失败上抛）");
        }
        throw new MediaBackendUnsupportedException(key);
    }

    /// <summary>释放候选后端；清理异常吞掉，避免掩盖本次打开结果。</summary>
    private static async ValueTask DisposeCandidateAsync(IMediaPlayer? inner)
    {
        if (inner is null)
            return;
        try { await inner.DisposeAsync().ConfigureAwait(false); }
        catch { /* 吞掉清理异常，避免掩盖回退或释放成因 */ }
    }

    /// <summary>在 <c>_gate</c> 内把本地偏好回灌到候选后端。</summary>
    private void ApplyLocalSettings(IMediaPlayer inner)
    {
        inner.Volume = _volume;
        inner.IsMuted = _isMuted;
        inner.PlaybackRate = _playbackRate;
        inner.Mode = _mode;
    }
}
