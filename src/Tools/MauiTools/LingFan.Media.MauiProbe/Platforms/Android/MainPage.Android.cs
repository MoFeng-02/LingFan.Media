using LingFan.Media.Abstractions;

namespace LingFan.Media.MauiProbe;

/// <summary>
/// 探针页 Android 部分：挂 AHB 帧所有权验收（TryClone 跨回调零拷贝持有）。
/// </summary>
/// <remarks>
/// 验收报告经控制台输出（Debug 构建 logcat 可读）：播放结束打一次，释放播放器时兜底再打（至多一次）。
/// 判据与失效面见 <see cref="AhbRetainChecker"/>。
/// </remarks>
public partial class MainPage
{
    private AhbRetainChecker? _retainChecker;

    partial void OnPlayerCreated(IMediaPlayer player)
    {
        _retainChecker?.Dispose();
        _retainChecker = new AhbRetainChecker(player);
    }

    partial void OnPlaybackEnded() => _retainChecker?.PrintReport();

    partial void OnPlayerReleasing()
    {
        _retainChecker?.PrintReport();
        _retainChecker?.Dispose();
        _retainChecker = null;
    }
}
