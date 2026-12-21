using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Audio.Tests.Fakes;

namespace LingFan.Media.Audio.Tests.Pipeline;

/// <summary>
/// <see cref="AudioPipelineConfig"/> 的委托序列生成与效果器复位钩子。
/// </summary>
/// <remarks>
/// <para>这一层是「配置快照」到「Core 管线可消费的纯 BCL 委托」之间的边界：
/// Core 不认识具体的音频效果类型，只认识 <c>Func&lt;AudioFrame, AudioFrame&gt;</c> 与 <c>Action</c>。
/// 边界走错的表现是分层倒置——靠编译依赖方向约束，但委托是否按序生成、
/// 是否对空链返回空数组、复位钩子是否为空链返回 null，这些都只能靠用例守。</para>
/// <para>空链返回空数组而不是含空元素的数组很关键：管线若拿到一个「空操作」委托，
/// 帧的所有权转移就会多一次无谓的 Dispose 与复制。</para>
/// </remarks>
public sealed class AudioPipelineConfigTests
{
    /// <summary>空效果链生成空委托数组，而不是含空元素的数组。</summary>
    [Fact]
    public void ToTransforms_EmptyEffects_ReturnsEmptyArray()
    {
        var config = new AudioPipelineConfig();

        config.ToTransforms().Should().BeEmpty();
    }

    /// <summary>空效果链的复位钩子为 null，宿主据此不注入钩子。</summary>
    [Fact]
    public void ResetEffects_EmptyEffects_ReturnsNull()
    {
        var config = new AudioPipelineConfig();

        config.ResetEffects().Should().BeNull();
    }

    /// <summary>委托按效果在列表中的顺序生成，链尾最后执行。</summary>
    [Fact]
    public void ToTransforms_PreservesEffectOrder()
    {
        var calls = new List<string>();
        var config = new AudioPipelineConfig
        {
            Effects = [new RecordingEffect("first", calls), new RecordingEffect("second", calls)],
        };

        var transforms = config.ToTransforms();
        var frame = FrameBytes.F32Frame(48000, 1, 0.5f);
        foreach (var transform in transforms) frame = transform(frame);

        calls.Should().Equal("first", "second");
        frame.Dispose();
    }

    /// <summary>委托数量与效果数量一致。</summary>
    [Fact]
    public void ToTransforms_CountMatchesEffects()
    {
        var config = new AudioPipelineConfig
        {
            Effects = [new RecordingEffect("a"), new RecordingEffect("b"), new RecordingEffect("c")],
        };

        config.ToTransforms().Should().HaveCount(3);
    }

    /// <summary>列表中的空元素被跳过，不生成会抛空引用的委托。</summary>
    [Fact]
    public void ToTransforms_SkipsNullEntries()
    {
        var config = new AudioPipelineConfig { Effects = [new RecordingEffect("a"), null!, new RecordingEffect("b")] };

        config.ToTransforms().Should().HaveCount(2);
    }

    /// <summary>复位钩子逐个调用效果器的 Reset。</summary>
    [Fact]
    public void ResetEffects_InvokesEveryEffectReset()
    {
        var first = new RecordingEffect("first");
        var second = new RecordingEffect("second");
        var config = new AudioPipelineConfig { Effects = [first, second] };

        config.ResetEffects()!();

        first.ResetCount.Should().Be(1);
        second.ResetCount.Should().Be(1);
    }

    /// <summary>复位钩子可反复调用，每次都作用到全部效果器。</summary>
    [Fact]
    public void ResetEffects_CanBeInvokedRepeatedly()
    {
        var effect = new RecordingEffect("e");
        var config = new AudioPipelineConfig { Effects = [effect] };
        var reset = config.ResetEffects()!;

        reset();
        reset();

        effect.ResetCount.Should().Be(2);
    }

    /// <summary>默认混音器设置为 null，表示不使用混音器。</summary>
    [Fact]
    public void MixerSettings_DefaultsToNull()
    {
        var config = new AudioPipelineConfig();

        config.MixerSettings.Should().BeNull();
    }

    /// <summary>混音器设置随快照一起携带。</summary>
    [Fact]
    public void MixerSettings_IsCarriedInSnapshot()
    {
        var settings = new MixerSettings { SampleRate = 48000, Channels = 2 };

        var config = new AudioPipelineConfig { MixerSettings = settings };

        config.MixerSettings.Should().BeSameAs(settings);
    }

    /// <summary>只记录调用顺序与次数的测试效果器，不做任何数据变换。</summary>
    private sealed class RecordingEffect : IAudioEffect
    {
        private readonly List<string>? _calls;

        public RecordingEffect(string name, List<string>? calls = null)
        {
            Name = name;
            _calls = calls;
        }

        public string Name { get; }

        public bool IsEnabled { get; set; } = true;

        public IReadOnlyList<AudioEffectParameter> Parameters { get; } =
        [
            new AudioEffectParameter("Noop", 0f, 0f, 1f),
        ];

        public int ResetCount { get; private set; }

        public AudioFrame Process(AudioFrame frame)
        {
            _calls?.Add(Name);
            return frame;
        }

        public void Reset()
        {
            ResetCount++;
        }
    }
}
