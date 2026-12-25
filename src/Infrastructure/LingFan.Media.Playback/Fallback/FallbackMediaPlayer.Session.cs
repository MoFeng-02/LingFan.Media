using LingFan.Media.Abstractions;

namespace LingFan.Media.Playback;

public sealed partial class FallbackMediaPlayer
{
    /// <summary>跟踪一个已提交后端的在途公共操作，归零后才允许销毁后端。</summary>
    private sealed class ActiveOperations(IMediaPlayer player)
    {
        private readonly object _gate = new();
        private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _count;
        private bool _retired;

        public IMediaPlayer Player { get; } = player;

        public Task Drained => _drained.Task;

        public bool TryEnter()
        {
            lock (_gate)
            {
                if (_retired) return false;
                _count++;
                return true;
            }
        }

        public void Exit()
        {
            lock (_gate)
            {
                if (--_count == 0 && _retired)
                    _drained.TrySetResult();
            }
        }

        public Task Retire()
        {
            lock (_gate)
            {
                _retired = true;
                if (_count == 0)
                    _drained.TrySetResult();
                return _drained.Task;
            }
        }
    }
}
