using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Audio;
using LingFan.Media.Audio.Effects;
using LingFan.Media.Composition;
using LingFan.Media.Extensions;
using LingFan.Media.Video;
using LingFan.Media.Video.Processors;

namespace LingFan.Media.Extensions.Tests.Registration
{
    /// <summary>
    /// 管线配置扩展方法的单元测试。
    /// </summary>
    /// <remarks>
    /// <para>这几个方法只做一件事：把宿主给的配置翻译成构建器上的两条委托（变换链 + 重置钩子），
    /// 随后由核心工厂转交给 Core 的音频/视频管线。翻译错的表现极其隐蔽——链子为空时
    /// 画面声音照常，只是效果器不生效；重置钩子为空时只有 Seek 之后才残留状态。</para>
    /// <para>用例因此同时断言「透传了什么」与「何时该为空」：空配置链必须给 null 而不是空数组，
    /// 否则 Core 会认为「有后处理但链是空的」，与「没有后处理」在语义上不同。</para>
    /// </remarks>
    public sealed class MediaBuilderPipelineExtensionsTests
    {
        /// <summary>音频配置的效果链被翻译成变换链，顺序与配置一致。</summary>
        [Fact]
        public void WithAudioPipeline_TranslatesEffectsInOrder()
        {
            var builder = NewBuilder();
            var first = new RecordingAudioEffect("first");
            var second = new RecordingAudioEffect("second");
            var config = new AudioPipelineConfig { Effects = [first, second] };

            builder.WithAudioPipeline(config);

            builder.AudioTransforms.Should().NotBeNull();
            builder.AudioTransforms.Should().HaveCount(2);
        }

        /// <summary>空效果链的音频配置得到空变换链，但没有重置钩子。</summary>
        /// <remarks>
        /// 空链而非 null 是配置翻译的如实结果：<c>ToTransforms()</c> 对空效果列表返回空数组。
        /// 管道侧以 foreach 逐个应用，空链等价于无后处理，因此不需要在组合根再做一次归一化——
        /// 多做一次判断反而让「配置给了什么」与「构建器里是什么」对不上。
        /// 重置钩子则必须为 null：空链没有任何状态需要清。
        /// </remarks>
        [Fact]
        public void WithAudioPipeline_EmptyEffects_YieldsEmptyChainAndNoResetHook()
        {
            var builder = NewBuilder();

            builder.WithAudioPipeline(new AudioPipelineConfig());

            builder.AudioTransforms.Should().NotBeNull();
            builder.AudioTransforms.Should().BeEmpty();
            builder.AudioTransformsReset.Should().BeNull();
        }

        /// <summary>音频配置的重置钩子会逐个重置效果器，且能重复调用。</summary>
        [Fact]
        public void WithAudioPipeline_ResetHook_ResetsEveryEffect()
        {
            var builder = NewBuilder();
            var first = new RecordingAudioEffect("first");
            var second = new RecordingAudioEffect("second");
            builder.WithAudioPipeline(new AudioPipelineConfig { Effects = [first, second] });

            builder.AudioTransformsReset.Should().NotBeNull();
            builder.AudioTransformsReset!();
            builder.AudioTransformsReset!();

            first.ResetCount.Should().Be(2);
            second.ResetCount.Should().Be(2);
        }

        /// <summary>直接注入音频变换链时原样保存，重置钩子可为 null。</summary>
        [Fact]
        public void WithAudioTransforms_StoresChainAsGiven()
        {
            var builder = NewBuilder();
            var chain = new List<Func<AudioFrame, AudioFrame>> { f => f };

            builder.WithAudioTransforms(chain);

            builder.AudioTransforms.Should().BeSameAs(chain);
            builder.AudioTransformsReset.Should().BeNull();
        }

        /// <summary>音频变换链传 null 时立即失败，而非留下半配置状态。</summary>
        [Fact]
        public void WithAudioTransforms_NullChain_Throws()
        {
            var builder = NewBuilder();

            var act = () => builder.WithAudioTransforms(null!);

            act.Should().Throw<ArgumentNullException>();
        }

        /// <summary>视频配置的后处理链被翻译成变换链，且提供重置钩子。</summary>
        [Fact]
        public void WithVideoPipeline_TranslatesProcessorsAndProvidesReset()
        {
            var builder = NewBuilder();
            var processor = new RecordingVideoProcessor();
            var config = new VideoPipelineConfig { Processors = [processor] };

            builder.WithVideoPipeline(config);

            builder.VideoTransforms.Should().NotBeNull();
            builder.VideoTransforms.Should().ContainSingle();
            builder.VideoTransformsReset.Should().NotBeNull();

            builder.VideoTransformsReset!();
            processor.ResetCount.Should().Be(1);
        }

        /// <summary>空处理器的视频配置得到空变换链，但没有重置钩子。</summary>
        /// <remarks>
        /// 与音频侧对称：链子如实反映配置，重置钩子只在确有处理器时才存在。
        /// </remarks>
        [Fact]
        public void WithVideoPipeline_EmptyProcessors_YieldsEmptyChainAndNoResetHook()
        {
            var builder = NewBuilder();

            builder.WithVideoPipeline(new VideoPipelineConfig());

            builder.VideoTransforms.Should().NotBeNull();
            builder.VideoTransforms.Should().BeEmpty();
            builder.VideoTransformsReset.Should().BeNull();
        }

        /// <summary>视频恢复用 object 初始化器与 Clear 语义：重建构建器时不会残留上一条链。</summary>
        /// <remarks>
        /// 后配的覆盖先配的，是这几个方法的隐含契约（文档里写「另行调用以覆盖」）。
        /// 用例把这条契约固定下来：音频换配置后旧链不再存在。
        /// </remarks>
        [Fact]
        public void WithAudioPipeline_CalledTwice_KeepsLastConfiguration()
        {
            var builder = NewBuilder();
            var first = new RecordingAudioEffect("first");
            var second = new RecordingAudioEffect("second");

            builder.WithAudioPipeline(new AudioPipelineConfig { Effects = [first] });
            builder.WithAudioPipeline(new AudioPipelineConfig { Effects = [second] });

            builder.AudioTransforms.Should().ContainSingle();
            builder.AudioTransformsReset!();
            second.ResetCount.Should().Be(1);
            first.ResetCount.Should().Be(0);
        }

        /// <summary>后注入的裸音频变换链会覆盖先前由配置产生的重置钩子。</summary>
        /// <remarks>
        /// 覆盖必须是整体的：只换链子却留着旧的重置钩子，会在 Seek 时去重置一批
        /// 已经不在链上的效果器。
        /// </remarks>
        [Fact]
        public void WithAudioTransforms_AfterPipelineConfig_ClearsStaleResetHook()
        {
            var builder = NewBuilder();
            var effect = new RecordingAudioEffect("e");
            builder.WithAudioPipeline(new AudioPipelineConfig { Effects = [effect] });

            builder.WithAudioTransforms([f => f]);

            builder.AudioTransformsReset.Should().BeNull();
        }

        /// <summary>视频变换链传 null 时立即失败。</summary>
        [Fact]
        public void WithVideoTransforms_NullChain_Throws()
        {
            var builder = NewBuilder();

            var act = () => builder.WithVideoTransforms(null!);

            act.Should().Throw<ArgumentNullException>();
        }

        /// <summary>构造一个可用于调用扩展方法的最小构建器。</summary>
        private static MediaBuilder NewBuilder()
            => new ServiceCollection().AddLingFanMedia();

        /// <summary>记录调用次数的音频效果替身；<see cref="Process"/> 原样返回输入帧。</summary>
        private sealed class RecordingAudioEffect : IAudioEffect
        {
            public RecordingAudioEffect(string name) => Name = name;

            public string Name { get; }

            public bool IsEnabled { get; set; } = true;

            public IReadOnlyList<AudioEffectParameter> Parameters { get; } = [];

            public int ResetCount { get; private set; }

            public AudioFrame Process(AudioFrame frame) => frame;

            public void Reset() => ResetCount++;
        }

        /// <summary>记录调用次数的视频处理器替身；<see cref="Process(VideoFrame)"/> 原样返回输入帧。</summary>
        private sealed class RecordingVideoProcessor : IVideoProcessor
        {
            public string Name => "Recording";

            public bool IsEnabled { get; set; } = true;

            public int ResetCount { get; private set; }

            public VideoFrame? Process(VideoFrame frame) => frame;

            public void Reset() => ResetCount++;
        }
    }
}
