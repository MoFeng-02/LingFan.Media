using AwesomeAssertions;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Core.Tests;

/// <summary>
/// <see cref="PlaybackController"/> 的状态迁移合法性：对全部 64 组（当前态, 目标态）逐一断言，
/// 并覆盖 CanPlay/CanSeek 的前置条件、OnError 强制收敛与 Reset 复位。
/// </summary>
/// <remarks>
/// 状态机漏掉一条边会让播放器卡在错误状态，多出一条边则会让未就绪的状态被当成可播。
/// 用例因此枚举完整矩阵而非抽查若干条：合法集合写死在用例里作为期望值，
/// 实现少一条或多一条都会立刻变红。并发安全归压力测试，这里只测单线程语义。
/// </remarks>
public sealed class PlaybackControllerTests
{
    /// <summary>文档规定的合法迁移（不含「任意态 → Error」与同状态幂等，这两类单独断言）。</summary>
    private static readonly HashSet<(MediaState From, MediaState To)> DeclaredTransitions =
    [
        (MediaState.Error, MediaState.Idle),
        (MediaState.Idle, MediaState.Opening),
        (MediaState.Opening, MediaState.Buffering),
        (MediaState.Opening, MediaState.Idle),
        (MediaState.Buffering, MediaState.Idle),
        (MediaState.Idle, MediaState.Playing),
        (MediaState.Idle, MediaState.Stopped),
        (MediaState.Playing, MediaState.Paused),
        (MediaState.Playing, MediaState.Stopped),
        (MediaState.Playing, MediaState.Ended),
        (MediaState.Paused, MediaState.Playing),
        (MediaState.Paused, MediaState.Stopped),
        (MediaState.Paused, MediaState.Ended),
        (MediaState.Ended, MediaState.Playing),
        (MediaState.Ended, MediaState.Stopped),
        (MediaState.Stopped, MediaState.Idle),
        (MediaState.Stopped, MediaState.Playing),
    ];

    private static readonly MediaState[] AllStates = Enum.GetValues<MediaState>();

    /// <summary>新建控制器停在 Idle。</summary>
    [Fact]
    public void NewController_StartsIdle()
    {
        new PlaybackController().CurrentState.Should().Be(MediaState.Idle);
    }

    /// <summary>完整迁移矩阵：合法集合内成功并落到目标态，集合外返回 false 且状态不变。</summary>
    [Fact]
    public void TransitionTo_FullMatrix_MatchesDeclaredTable()
    {
        foreach (MediaState from in AllStates)
        {
            foreach (MediaState to in AllStates)
            {
                var controller = new PlaybackController();
                ForceState(controller, from);

                bool expected = from == to
                    || to == MediaState.Error
                    || DeclaredTransitions.Contains((from, to));

                bool actual = controller.TransitionTo(to);

                actual.Should().Be(expected, "迁移 {0} → {1} 的判定与文档不一致", from, to);
                controller.CurrentState.Should().Be(expected ? to : from,
                    "迁移 {0} → {1} 后状态不符合预期", from, to);
            }
        }
    }

    /// <summary>任何状态都能转入 Error（失败必须可登记）。</summary>
    [Theory]
    [InlineData(MediaState.Idle)]
    [InlineData(MediaState.Opening)]
    [InlineData(MediaState.Buffering)]
    [InlineData(MediaState.Playing)]
    [InlineData(MediaState.Paused)]
    [InlineData(MediaState.Stopped)]
    [InlineData(MediaState.Ended)]
    [InlineData(MediaState.Error)]
    public void TransitionTo_Error_FromAnyState_Succeeds(MediaState from)
    {
        var controller = new PlaybackController();
        ForceState(controller, from);

        controller.TransitionTo(MediaState.Error).Should().BeTrue();
        controller.CurrentState.Should().Be(MediaState.Error);
    }

    /// <summary>未声明的迁移被拒绝，且不产生部分变更。</summary>
    [Theory]
    [InlineData(MediaState.Idle, MediaState.Paused)]
    [InlineData(MediaState.Idle, MediaState.Buffering)]
    [InlineData(MediaState.Buffering, MediaState.Playing)]
    [InlineData(MediaState.Opening, MediaState.Playing)]
    [InlineData(MediaState.Paused, MediaState.Idle)]
    [InlineData(MediaState.Paused, MediaState.Opening)]
    [InlineData(MediaState.Ended, MediaState.Idle)]
    [InlineData(MediaState.Ended, MediaState.Opening)]
    [InlineData(MediaState.Stopped, MediaState.Paused)]
    [InlineData(MediaState.Error, MediaState.Playing)]
    public void TransitionTo_UndeclaredPair_ReturnsFalseAndKeepsState(MediaState from, MediaState to)
    {
        var controller = new PlaybackController();
        ForceState(controller, from);

        controller.TransitionTo(to).Should().BeFalse();

        controller.CurrentState.Should().Be(from);
    }

    /// <summary>Idle/Paused/Stopped/Ended 且源已打开时可播。</summary>
    [Theory]
    [InlineData(MediaState.Idle)]
    [InlineData(MediaState.Paused)]
    [InlineData(MediaState.Stopped)]
    [InlineData(MediaState.Ended)]
    public void CanPlay_PlayableStates_ReturnsTrue(MediaState state)
    {
        var controller = new PlaybackController();
        ForceState(controller, state);

        controller.CanPlay(sourceOpened: true).Should().BeTrue();
    }

    /// <summary>Playing 不在可播集合内：重复播放由播放器幂等早退，不经本判定。</summary>
    [Theory]
    [InlineData(MediaState.Opening)]
    [InlineData(MediaState.Buffering)]
    [InlineData(MediaState.Playing)]
    [InlineData(MediaState.Error)]
    public void CanPlay_OtherStates_ReturnsFalse(MediaState state)
    {
        var controller = new PlaybackController();
        ForceState(controller, state);

        controller.CanPlay(sourceOpened: true).Should().BeFalse();
    }

    /// <summary>源未打开时任何状态都不可播（Idle 同时表示「从未打开」）。</summary>
    [Theory]
    [InlineData(MediaState.Idle)]
    [InlineData(MediaState.Paused)]
    [InlineData(MediaState.Stopped)]
    [InlineData(MediaState.Ended)]
    public void CanPlay_SourceNotOpened_ReturnsFalse(MediaState state)
    {
        var controller = new PlaybackController();
        ForceState(controller, state);

        controller.CanPlay(sourceOpened: false).Should().BeFalse();
    }

    /// <summary>源已打开且不在 Opening/Error 时可定位。</summary>
    [Theory]
    [InlineData(MediaState.Idle)]
    [InlineData(MediaState.Buffering)]
    [InlineData(MediaState.Playing)]
    [InlineData(MediaState.Paused)]
    [InlineData(MediaState.Stopped)]
    [InlineData(MediaState.Ended)]
    public void CanSeek_SeekableStates_ReturnsTrue(MediaState state)
    {
        var controller = new PlaybackController();
        ForceState(controller, state);

        controller.CanSeek(sourceOpened: true).Should().BeTrue();
    }

    [Theory]
    [InlineData(MediaState.Opening)]
    [InlineData(MediaState.Error)]
    public void CanSeek_OpeningOrError_ReturnsFalse(MediaState state)
    {
        var controller = new PlaybackController();
        ForceState(controller, state);

        controller.CanSeek(sourceOpened: true).Should().BeFalse();
    }

    /// <summary>源未打开时不可定位。</summary>
    [Theory]
    [InlineData(MediaState.Idle)]
    [InlineData(MediaState.Playing)]
    [InlineData(MediaState.Paused)]
    public void CanSeek_SourceNotOpened_ReturnsFalse(MediaState state)
    {
        var controller = new PlaybackController();
        ForceState(controller, state);

        controller.CanSeek(sourceOpened: false).Should().BeFalse();
    }

    /// <summary>OnError 无条件收敛到 Error，即便当前状态本不允许迁移过去。</summary>
    [Fact]
    public void OnError_FromPlaying_ForcesErrorState()
    {
        var controller = new PlaybackController();
        ForceState(controller, MediaState.Playing);

        controller.OnError(new MediaErrorEventArgs(MediaErrorCode.DecoderError, "解码失败"));

        controller.CurrentState.Should().Be(MediaState.Error);
    }

    /// <summary>OnError 幂等：已处于 Error 时重复上报不改变状态。</summary>
    [Fact]
    public void OnError_CalledTwice_StaysError()
    {
        var controller = new PlaybackController();
        var error = new MediaErrorEventArgs(MediaErrorCode.NetworkError, "断线");

        controller.OnError(error);
        controller.OnError(error);

        controller.CurrentState.Should().Be(MediaState.Error);
    }

    /// <summary>Reset 从 Error 回到 Idle，随后可重新打开。</summary>
    [Fact]
    public void Reset_FromError_ReturnsToIdle()
    {
        var controller = new PlaybackController();
        controller.OnError(new MediaErrorEventArgs(MediaErrorCode.Unknown, "x"));

        controller.Reset();

        controller.CurrentState.Should().Be(MediaState.Idle);
        controller.TransitionTo(MediaState.Opening).Should().BeTrue();
    }

    /// <summary>Reset 在任意状态都可用（含正常播放中）。</summary>
    [Theory]
    [InlineData(MediaState.Playing)]
    [InlineData(MediaState.Paused)]
    [InlineData(MediaState.Ended)]
    [InlineData(MediaState.Stopped)]
    [InlineData(MediaState.Idle)]
    public void Reset_FromAnyState_ReturnsToIdle(MediaState from)
    {
        var controller = new PlaybackController();
        ForceState(controller, from);

        controller.Reset();

        controller.CurrentState.Should().Be(MediaState.Idle);
    }

    /// <summary>典型播放链路：打开 → 缓冲 → 就绪 → 播放 → 暂停 → 播放 → 结束 → 停止。</summary>
    [Fact]
    public void FullPlaybackCycle_AllTransitionsSucceed()
    {
        var controller = new PlaybackController();

        controller.TransitionTo(MediaState.Opening).Should().BeTrue();
        controller.TransitionTo(MediaState.Buffering).Should().BeTrue();
        controller.TransitionTo(MediaState.Idle).Should().BeTrue();
        controller.TransitionTo(MediaState.Playing).Should().BeTrue();
        controller.TransitionTo(MediaState.Paused).Should().BeTrue();
        controller.TransitionTo(MediaState.Playing).Should().BeTrue();
        controller.TransitionTo(MediaState.Ended).Should().BeTrue();
        controller.TransitionTo(MediaState.Stopped).Should().BeTrue();

        controller.CurrentState.Should().Be(MediaState.Stopped);
    }

    /// <summary>把控制器推到指定状态：沿声明的合法路径逐步走，避免用反射改私有字段。</summary>
    private static void ForceState(PlaybackController controller, MediaState target)
    {
        if (controller.CurrentState == target)
            return;

        if (target == MediaState.Error)
        {
            controller.OnError(new MediaErrorEventArgs(MediaErrorCode.Unknown, "构造测试前置状态"));
            return;
        }

        controller.Reset();

        switch (target)
        {
            case MediaState.Idle:
                return;
            case MediaState.Opening:
                controller.TransitionTo(MediaState.Opening).Should().BeTrue();
                return;
            case MediaState.Buffering:
                controller.TransitionTo(MediaState.Opening).Should().BeTrue();
                controller.TransitionTo(MediaState.Buffering).Should().BeTrue();
                return;
            case MediaState.Playing:
                controller.TransitionTo(MediaState.Playing).Should().BeTrue();
                return;
            case MediaState.Paused:
                controller.TransitionTo(MediaState.Playing).Should().BeTrue();
                controller.TransitionTo(MediaState.Paused).Should().BeTrue();
                return;
            case MediaState.Ended:
                controller.TransitionTo(MediaState.Playing).Should().BeTrue();
                controller.TransitionTo(MediaState.Ended).Should().BeTrue();
                return;
            case MediaState.Stopped:
                controller.TransitionTo(MediaState.Playing).Should().BeTrue();
                controller.TransitionTo(MediaState.Stopped).Should().BeTrue();
                return;
            default:
                throw new ArgumentOutOfRangeException(nameof(target), target, "未覆盖的前置状态。");
        }
    }
}
