using LingFan.Media.Abstractions;

namespace LingFan.Media.Playback.Tests.Fakes
{
    /// <summary>
    /// 可编排的播放器替身：记录调用、可指定打开成功或失败、可主动触发事件。
    /// </summary>
    /// <remarks>
    /// <para>手写而不是用 mock 框架，因为回退调度关心的是「哪个后端被创建、失败后是否被释放、
    /// 事件是否透传」这类跨对象的时序，替身自己记状态比在用例里拼验证调用更直观。</para>
    /// <para>失败由 <see cref="OpenException"/> 指定，null 表示打开成功。</para>
    /// </remarks>
    internal sealed class FakeMediaPlayer : IMediaPlayer
    {
        public FakeMediaPlayer(string backendName) => BackendName = backendName;

        /// <summary>本替身代表的后端名，用于断言「是哪个后端被选中」。</summary>
        public string BackendName { get; }

        /// <summary>打开时要抛出的异常；null 表示打开成功。</summary>
        public Exception? OpenException { get; init; }

        /// <summary>打开时观察到的取消令牌，用于断言取消被如实传播。</summary>
        public CancellationToken ObservedToken { get; private set; }

        /// <summary>打开次数。</summary>
        public int OpenCount { get; private set; }

        /// <summary>同步释放次数。</summary>
        public int DisposeCount { get; private set; }

        /// <summary>异步释放次数。</summary>
        public int DisposeAsyncCount { get; private set; }

        /// <summary>是否已释放。</summary>
        public bool IsDisposed => DisposeCount + DisposeAsyncCount > 0;

        /// <summary>打开成功后被赋值的本地设置，按「音量/静音/速率/模式」记录。</summary>
        public (float Volume, bool IsMuted, float Rate, ProcessingMode Mode)? AppliedSettings { get; set; }

        /// <summary>设置音量时要抛出的异常；null 表示正常赋值。用于模拟打开成功后的本地设置回灌失败。</summary>
        public Exception? ApplySettingsException { get; init; }

        /// <inheritdoc />
        public MediaState State { get; set; } = MediaState.Idle;

        /// <inheritdoc />
        public TimeSpan Position { get; set; } = TimeSpan.Zero;

        /// <inheritdoc />
        public TimeSpan Duration { get; set; } = TimeSpan.Zero;

        private float _volume = 1f;

        /// <inheritdoc />
        public float Volume
        {
            get => _volume;
            set
            {
                ObjectDisposedException.ThrowIf(IsDisposed, this);
                if (ApplySettingsException is not null)
                    throw ApplySettingsException;
                _volume = value;
            }
        }

        /// <inheritdoc />
        public bool IsMuted { get; set; }

        /// <inheritdoc />
        public float PlaybackRate { get; set; } = 1f;

        /// <inheritdoc />
        public ProcessingMode Mode { get; set; } = ProcessingMode.RealTime;

        /// <inheritdoc />
        public IMediaSession? Session { get; set; }

        /// <inheritdoc />
        public long VideoDroppedFrames { get; set; }

        /// <summary>播放调用次数。</summary>
        public int PlayCount { get; private set; }

        /// <inheritdoc />
        public Task OpenAsync(IMediaSource source, CancellationToken ct = default)
        {
            OpenCount++;
            ObservedToken = ct;
            if (OpenException is not null) return Task.FromException(OpenException);
            State = MediaState.Playing;
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task PlayAsync()
        {
            PlayCount++;
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task PauseAsync() => Task.CompletedTask;

        /// <inheritdoc />
        public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;

        /// <inheritdoc />
        public Task SeekAsync(TimeSpan position, CancellationToken ct = default) => Task.CompletedTask;

        /// <inheritdoc />
        public event EventHandler<MediaStateChangedEventArgs> StateChanged = delegate { };

        /// <inheritdoc />
        public event EventHandler<MediaErrorEventArgs> ErrorOccurred = delegate { };

        /// <inheritdoc />
        public event EventHandler<TimeSpan> PositionChanged = delegate { };

        /// <inheritdoc />
        public event EventHandler<SubtitleFrame?> SubtitleReceived = delegate { };

        /// <inheritdoc />
        public event Action<AudioFrame>? AudioDataAvailable;

        /// <inheritdoc />
        public event Action<VideoFrame>? VideoFrameAvailable;

        /// <summary>触发状态变更事件，供断言透传用。</summary>
        public void RaiseStateChanged(MediaState oldState, MediaState newState)
            => StateChanged(this, new MediaStateChangedEventArgs(oldState, newState));

        /// <summary>触发位置变更事件。</summary>
        public void RaisePositionChanged(TimeSpan position) => PositionChanged(this, position);

        /// <summary>触发错误事件。</summary>
        public void RaiseError(MediaErrorEventArgs args) => ErrorOccurred(this, args);

        /// <summary>触发字幕事件，供断言透传用。</summary>
        public void RaiseSubtitle(SubtitleFrame? frame) => SubtitleReceived(this, frame);

        /// <summary>触发音频帧事件；无订阅者时应静默不抛。</summary>
        public void RaiseAudioFrame(AudioFrame frame) => AudioDataAvailable?.Invoke(frame);

        /// <summary>触发视频帧事件；无订阅者时应静默不抛。</summary>
        public void RaiseVideoFrame(VideoFrame frame) => VideoFrameAvailable?.Invoke(frame);

        /// <inheritdoc />
        public void Dispose()
        {
            DisposeCount++;
            State = MediaState.Stopped;
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            DisposeAsyncCount++;
            State = MediaState.Stopped;
            return ValueTask.CompletedTask;
        }
    }
}
