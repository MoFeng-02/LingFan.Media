using AwesomeAssertions;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Video.Tests.Tracks;

/// <summary>
/// <see cref="VideoTrack"/> 的激活状态与信息持有。
/// </summary>
/// <remarks>
/// 轨道包装体几乎没有逻辑，但「默认未激活」是刻意的：轨道由宿主显式激活后才参与解码。
/// 默认值反了的表现是「打开文件就自动出画面」，多轨文件的轨选择逻辑随即失效，
/// 而现象看起来像播放器不听配置。
/// </remarks>
public sealed class VideoTrackTests
{
    /// <summary>新轨道持有传入的媒体轨道信息。</summary>
    [Fact]
    public void Constructor_HoldsMediaTrackInfo()
    {
        var info = new MediaTrack { Index = 1, Type = TrackType.Video, VideoCodec = VideoCodec.H264 };

        var track = new VideoTrack(info);

        track.Info.Should().BeSameAs(info);
        track.Info.Index.Should().Be(1);
    }

    /// <summary>新轨道默认未激活，须由宿主显式激活后才参与解码。</summary>
    [Fact]
    public void NewTrack_IsInactiveByDefault()
    {
        var track = new VideoTrack(new MediaTrack { Index = 0, Type = TrackType.Video });

        track.IsActive.Should().BeFalse();
    }

    /// <summary>激活后参与解码，停用后退出解码。</summary>
    [Fact]
    public void ActivateThenDeactivate_TogglesState()
    {
        var track = new VideoTrack(new MediaTrack { Index = 0, Type = TrackType.Video });

        track.Activate();
        track.IsActive.Should().BeTrue();

        track.Deactivate();
        track.IsActive.Should().BeFalse();
    }

    /// <summary>重复激活保持激活，不会翻转。</summary>
    [Fact]
    public void ActivateTwice_StaysActive()
    {
        var track = new VideoTrack(new MediaTrack { Index = 0, Type = TrackType.Video });

        track.Activate();
        track.Activate();

        track.IsActive.Should().BeTrue();
    }

    /// <summary>构造时轨道信息为空引用直接拒绝。</summary>
    [Fact]
    public void Constructor_NullInfo_Throws()
    {
        Action act = () => _ = new VideoTrack(null!);

        act.Should().Throw<ArgumentNullException>();
    }
}
