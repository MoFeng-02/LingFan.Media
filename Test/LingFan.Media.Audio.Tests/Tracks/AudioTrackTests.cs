using AwesomeAssertions;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Audio.Tests.Tracks;

/// <summary>
/// <see cref="AudioTrack"/> 的激活状态与信息持有。
/// </summary>
/// <remarks>
/// 轨道包装体本身几乎没有逻辑，但它承载两件事：媒体轨道信息（不可变）与激活状态（可变）。
/// 用例只钉这两条——尤其是「默认未激活」：轨道由宿主显式激活后才解码，
/// 默认值反了的表现是「打开文件就自动出声」，取消了轨选择反而更难查。
/// </remarks>
public sealed class AudioTrackTests
{
    /// <summary>新轨道持有传入的媒体轨道信息。</summary>
    [Fact]
    public void Constructor_HoldsMediaTrackInfo()
    {
        var info = new MediaTrack { Index = 2, Type = TrackType.Audio, AudioCodec = AudioCodec.AAC };

        var track = new AudioTrack(info);

        track.Info.Should().BeSameAs(info);
        track.Info.Index.Should().Be(2);
    }

    /// <summary>新轨道默认未激活，须由宿主显式激活后才参与解码。</summary>
    /// <remarks>默认激活会让「打开文件即出声」，轨选择逻辑失效且难以发现。</remarks>
    [Fact]
    public void NewTrack_IsInactiveByDefault()
    {
        var track = new AudioTrack(new MediaTrack { Index = 0, Type = TrackType.Audio });

        track.IsActive.Should().BeFalse();
    }

    /// <summary>停用后管线跳过该轨，重新激活后恢复。</summary>
    [Fact]
    public void DeactivateThenActivate_TogglesState()
    {
        var track = new AudioTrack(new MediaTrack { Index = 0, Type = TrackType.Audio });

        track.Deactivate();
        track.IsActive.Should().BeFalse();

        track.Activate();
        track.IsActive.Should().BeTrue();
    }

    /// <summary>重复停用保持停用，不会翻转。</summary>
    [Fact]
    public void DeactivateTwice_StaysInactive()
    {
        var track = new AudioTrack(new MediaTrack { Index = 0, Type = TrackType.Audio });

        track.Deactivate();
        track.Deactivate();

        track.IsActive.Should().BeFalse();
    }

    /// <summary>构造时轨道信息为空引用直接拒绝。</summary>
    [Fact]
    public void Constructor_NullInfo_Throws()
    {
        Action act = () => _ = new AudioTrack(null!);

        act.Should().Throw<ArgumentNullException>();
    }
}
