using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Audio.Tests.Fakes;

namespace LingFan.Media.Audio.Tests.Effects;

/// <summary>
/// <see cref="EffectChain"/> 的串联顺序、所有权转移与空链行为。
/// </summary>
/// <remarks>
/// <para>效果器契约的核心是所有权：启用时必须接管并释放输入帧、返回新帧；
/// 禁用时必须原样返回输入帧且不释放它。链上任何一环破坏这条约定，
/// 都会表现为帧被提前释放（读到清零数据）或帧永不释放（内存持续增长），
/// 而两者在听感上都只是「跑一会儿就出问题」。</para>
/// <para>用例因此对每一环都同时断言「返回了什么」和「输入帧是否已释放」。</para>
/// </remarks>
public sealed class EffectChainTests
{
    /// <summary>空链原样返回输入帧，既不释放也不复制。</summary>
    [Fact]
    public void Process_EmptyChain_ReturnsSameFrame()
    {
        var chain = new EffectChain();
        var frame = FrameBytes.F32Frame(48000, 1, 0.5f);

        var result = chain.Process(frame);

        result.Should().BeSameAs(frame);
        frame.IsDisposed.Should().BeFalse();
        frame.Dispose();
    }

    /// <summary>按加入顺序依次处理，顺序影响结果。</summary>
    /// <remarks>两个增益相反的记录器各乘一个系数，顺序决定中间值——这里用顺序敏感的组合验证串联方向。</remarks>
    [Fact]
    public void Process_MultipleEffects_RunsInInsertionOrder()
    {
        var chain = new EffectChain();
        var first = new RecordingEffect("first", 2f);
        var second = new RecordingEffect("second", 3f);
        chain.AddEffect(first);
        chain.AddEffect(second);
        var frame = FrameBytes.F32Frame(48000, 1, 0.5f);

        var result = chain.Process(frame);

        first.SeenInput.Should().Be(0.5f);
        second.SeenInput.Should().Be(1f);
        FrameBytes.ReadF32(result.Data.Span).Should().Equal(3f);
        result.Dispose();
        frame.IsDisposed.Should().BeTrue();
    }

    /// <summary>链中某一环禁用时该环透传，其余环照常执行。</summary>
    [Fact]
    public void Process_DisabledEffect_PassesThroughThatStage()
    {
        var chain = new EffectChain();
        var disabled = new RecordingEffect("off", 10f) { IsEnabled = false };
        var enabled = new RecordingEffect("on", 2f);
        chain.AddEffect(disabled);
        chain.AddEffect(enabled);
        var frame = FrameBytes.F32Frame(48000, 1, 0.5f);

        var result = chain.Process(frame);

        disabled.ProcessCallCount.Should().Be(1);
        FrameBytes.ReadF32(result.Data.Span).Should().Equal(1f);
        result.Dispose();
    }

    /// <summary>移除后不再参与处理。</summary>
    [Fact]
    public void RemoveEffect_StopsParticipation()
    {
        var chain = new EffectChain();
        var effect = new RecordingEffect("e", 2f);
        chain.AddEffect(effect);
        chain.RemoveEffect(effect);
        var frame = FrameBytes.F32Frame(48000, 1, 0.5f);

        chain.Process(frame).Should().BeSameAs(frame);

        effect.ProcessCallCount.Should().Be(0);
        frame.Dispose();
    }

    /// <summary>加入空引用直接拒绝。</summary>
    [Fact]
    public void AddEffect_Null_Throws()
    {
        var chain = new EffectChain();

        Action act = () => chain.AddEffect(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    /// <summary>处理空引用帧直接拒绝。</summary>
    [Fact]
    public void Process_NullFrame_Throws()
    {
        var chain = new EffectChain();

        Action act = () => chain.Process(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    /// <summary>效果列表按加入顺序暴露。</summary>
    [Fact]
    public void Effects_ExposesInsertionOrder()
    {
        var chain = new EffectChain();
        chain.AddEffect(new RecordingEffect("a", 1f));
        chain.AddEffect(new RecordingEffect("b", 1f));

        chain.Effects.Select(e => e.Name).Should().Equal("a", "b");
    }

    /// <summary>
    /// 记录输入值并按固定系数缩放的测试效果器。
    /// </summary>
    /// <remarks>刻意做成最简单的可观察变换，让链条顺序与所有权两个维度都能被单独断言。</remarks>
    private sealed class RecordingEffect : IAudioEffect
    {
        private readonly float _scale;
        private int _processCallCount;

        public RecordingEffect(string name, float scale)
        {
            Name = name;
            _scale = scale;
        }

        public string Name { get; }

        public bool IsEnabled { get; set; } = true;

        public IReadOnlyList<AudioEffectParameter> Parameters { get; } =
        [
            new AudioEffectParameter("Scale", 1f, 0f, 100f),
        ];

        public float SeenInput { get; private set; }

        public int ProcessCallCount => _processCallCount;

        public AudioFrame Process(AudioFrame frame)
        {
            _processCallCount++;
            if (!IsEnabled) return frame;

            var samples = FrameBytes.ReadF32(frame.Data.Span);
            SeenInput = samples[0];
            var scaled = new float[samples.Length];
            for (int i = 0; i < samples.Length; i++) scaled[i] = samples[i] * _scale;
            int sampleRate = frame.SampleRate;
            int channels = frame.Channels;
            frame.Dispose();
            return FrameBytes.F32Frame(sampleRate, channels, scaled);
        }

        public void Reset()
        {
            SeenInput = 0f;
            _processCallCount = 0;
        }
    }
}
