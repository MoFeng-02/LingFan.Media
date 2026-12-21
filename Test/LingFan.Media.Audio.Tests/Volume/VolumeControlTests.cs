using AwesomeAssertions;
using LingFan.Media.Audio.Tests.Fakes;

namespace LingFan.Media.Audio.Tests.Volume;

/// <summary>
/// <see cref="VolumeControl"/> 的音量钳制、静音叠加与渐变插值。
/// </summary>
/// <remarks>
/// <para>渐变存在的唯一理由是避免爆音：直接跳变会让波形出现阶跃，扬声器把它放成一声「啪」。
/// 所以用例关心的不是插值公式本身，而是三件事——渐变期间的读数必须落在起止之间、
/// 到点必须精确收敛到目标、以及渐变被写操作打断时不能留下半截状态。</para>
/// <para>时间基准是 <see cref="Environment.TickCount64"/>，其粒度粗于 1 毫秒。
/// 因此渐变中途只能断言区间，只有「超过时长之后」才断言精确值；
/// 用短时长配合足够长的等待来消除调度抖动带来的不确定性。</para>
/// </remarks>
public sealed class VolumeControlTests
{
    /// <summary>新控制器的音量为满值且未静音。</summary>
    [Fact]
    public void NewControl_IsFullAndUnmuted()
    {
        var control = new VolumeControl();

        control.Volume.Should().Be(1f);
        control.IsMuted.Should().BeFalse();
        control.GetEffectiveVolume().Should().Be(1f);
    }

    /// <summary>直接赋值越界时钳制到 [0,1]。</summary>
    [Theory]
    [InlineData(1.5f, 1f)]
    [InlineData(-0.2f, 0f)]
    [InlineData(0.42f, 0.42f)]
    public void Volume_OutOfRange_Clamps(float assigned, float expected)
    {
        var control = new VolumeControl { Volume = assigned };

        control.Volume.Should().Be(expected);
    }

    /// <summary>静音时有效音量为零，而设定的音量本身保持不变。</summary>
    [Fact]
    public void Muted_EffectiveVolumeIsZeroButVolumePreserved()
    {
        var control = new VolumeControl { Volume = 0.6f };

        control.IsMuted = true;

        control.GetEffectiveVolume().Should().Be(0f);
        control.Volume.Should().Be(0.6f);
    }

    /// <summary>解除静音后有效音量回到设定值。</summary>
    [Fact]
    public void Unmute_RestoresEffectiveVolume()
    {
        var control = new VolumeControl { Volume = 0.6f, IsMuted = true };

        control.IsMuted = false;

        control.GetEffectiveVolume().Should().Be(0.6f);
    }

    /// <summary>时长为零的渐变立即生效，不进入渐变状态。</summary>
    [Fact]
    public void ApplyRamp_ZeroDuration_SetsVolumeImmediately()
    {
        var control = new VolumeControl { Volume = 1f };

        control.ApplyRamp(0.25f, TimeSpan.Zero);

        control.Volume.Should().Be(0.25f);
    }

    /// <summary>负时长的渐变同样立即生效，不会被当成「永不完成」。</summary>
    [Fact]
    public void ApplyRamp_NegativeDuration_SetsVolumeImmediately()
    {
        var control = new VolumeControl { Volume = 1f };

        control.ApplyRamp(0.25f, TimeSpan.FromMilliseconds(-10));

        control.Volume.Should().Be(0.25f);
    }

    /// <summary>渐变目标越界时被钳制，而非把越界值留给插值。</summary>
    [Fact]
    public void ApplyRamp_OutOfRangeTarget_ClampsAfterCompletion()
    {
        var control = new VolumeControl { Volume = 0f };

        control.ApplyRamp(5f, TimeSpan.FromMilliseconds(10));
        Thread.Sleep(120);

        control.Volume.Should().Be(1f);
    }

    /// <summary>渐变期间读数从起点向终点推进，落在两端之间。</summary>
    /// <remarks>时间粒度粗于 1 毫秒，因此只断言区间而不断言具体进度值。</remarks>
    [Fact]
    public void ApplyRamp_DuringRamp_VolumeBetweenStartAndTarget()
    {
        var control = new VolumeControl { Volume = 0f };

        control.ApplyRamp(1f, TimeSpan.FromMilliseconds(800));
        Thread.Sleep(120);
        float during = control.Volume;

        during.Should().BeGreaterThan(0f);
        during.Should().BeLessThan(1f);
    }

    /// <summary>渐变结束后读数精确等于目标值，且此后不再变化。</summary>
    [Fact]
    public void ApplyRamp_AfterDuration_ConvergesToTarget()
    {
        var control = new VolumeControl { Volume = 0f };

        control.ApplyRamp(0.75f, TimeSpan.FromMilliseconds(20));
        Thread.Sleep(150);

        control.Volume.Should().Be(0.75f);
        control.Volume.Should().Be(0.75f);
    }

    /// <summary>向零渐变（淡出）同样收敛到零，不会停在残留值上。</summary>
    [Fact]
    public void ApplyRamp_ToZero_ConvergesToSilence()
    {
        var control = new VolumeControl { Volume = 1f };

        control.ApplyRamp(0f, TimeSpan.FromMilliseconds(20));
        Thread.Sleep(150);

        control.Volume.Should().Be(0f);
    }

    /// <summary>渐变期间的读数单调不降（升向目标）。</summary>
    [Fact]
    public void ApplyRamp_Ascending_IsMonotonic()
    {
        var control = new VolumeControl { Volume = 0.2f };
        control.ApplyRamp(1f, TimeSpan.FromMilliseconds(600));

        float first = control.Volume;
        Thread.Sleep(100);
        float second = control.Volume;

        second.Should().BeGreaterThanOrEqualTo(first);
    }

    /// <summary>渐变期间直接赋音量会打断渐变，读数立刻等于新值。</summary>
    [Fact]
    public void VolumeSetter_DuringRamp_CancelsRamp()
    {
        var control = new VolumeControl { Volume = 0f };
        control.ApplyRamp(1f, TimeSpan.FromSeconds(5));

        control.Volume = 0.3f;

        control.Volume.Should().Be(0.3f);
        Thread.Sleep(60);
        control.Volume.Should().Be(0.3f);
    }

    /// <summary>静音优先于渐变：渐变进行中静音，有效音量立即为零。</summary>
    [Fact]
    public void MuteDuringRamp_EffectiveVolumeIsZero()
    {
        var control = new VolumeControl { Volume = 0f };
        control.ApplyRamp(1f, TimeSpan.FromSeconds(5));

        control.IsMuted = true;

        control.GetEffectiveVolume().Should().Be(0f);
    }

    /// <summary>重复调用渐变时以调用那一刻的读数为新起点，不叠加也不跳变。</summary>
    [Fact]
    public void ApplyRamp_Twice_RestartsFromCurrentValue()
    {
        var control = new VolumeControl { Volume = 0f };
        control.ApplyRamp(1f, TimeSpan.FromSeconds(5));
        Thread.Sleep(80);
        float midway = control.Volume;

        control.ApplyRamp(0f, TimeSpan.FromMilliseconds(20));
        Thread.Sleep(150);

        control.Volume.Should().Be(0f);
        midway.Should().BeGreaterThan(0f);
    }

    /// <summary>零时长渐变也会清掉先前未完成的渐变状态。</summary>
    [Fact]
    public void ApplyRamp_ZeroDurationAfterRamp_LeavesNoResidualRamp()
    {
        var control = new VolumeControl { Volume = 0f };
        control.ApplyRamp(1f, TimeSpan.FromSeconds(5));

        control.ApplyRamp(0.5f, TimeSpan.Zero);
        Thread.Sleep(60);

        control.Volume.Should().Be(0.5f);
    }

    /// <summary>渐变不改变静音标志，淡入淡出与静音是两条独立通道。</summary>
    [Fact]
    public void ApplyRamp_DoesNotTouchMuteFlag()
    {
        var control = new VolumeControl { Volume = 0.5f };

        control.ApplyRamp(0f, TimeSpan.FromMilliseconds(10));

        control.IsMuted.Should().BeFalse();
    }
}
