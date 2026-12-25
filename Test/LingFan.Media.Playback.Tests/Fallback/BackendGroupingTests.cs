using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Playback.Tests.Fakes;
using AudioFakes = LingFan.Media.Playback.Tests.Fakes.Audio;
using VideoFakes = LingFan.Media.Playback.Tests.Fakes.Video;

namespace LingFan.Media.Playback.Tests.Fallback
{
    /// <summary>
    /// 后端分组规则的单元测试。
    /// </summary>
    /// <remarks>
    /// <para>分组决定「回退顺位」与「谁跟谁配成一组」，它错了两类问题会同时冒出来：
    /// 一是组数被最短集合截断（多余后端静默消失，某些格式永远打不开）；
    /// 二是按索引对齐把不相关的工厂错配（本该走 FFmpeg 的文件落到别家解码器上）。</para>
    /// <para>用例因此盯住名字配对的正反面：同名必须成组、异名必须不串组、
    /// 独立注册的解码后端必须仍能作为候选出现，且整体顺序始终跟着解封装器的注册序。</para>
    /// </remarks>
    public sealed class BackendGroupingTests
    {
        /// <summary>同名解封装器与解码器应聚成一组，并带上同名字幕工厂。</summary>
        [Fact]
        public void Group_SameNameFactories_FormsSingleBackend()
        {
            var demuxer = new AlphaDemuxerFactory();
            var video = new VideoFakes.AlphaDecoderFactory();
            var audio = new AudioFakes.AlphaDecoderFactory();
            var subtitle = new AlphaSubtitleDecoderFactory();

            var groups = BackendGrouping.Group([demuxer], [video], [audio], [subtitle]);

            groups.Should().ContainSingle();
            groups[0].Name.Should().Be("Alpha");
            groups[0].Demuxer.Should().BeSameAs(demuxer);
            groups[0].VideoDecoder.Should().BeSameAs(video);
            groups[0].AudioDecoder.Should().BeSameAs(audio);
            groups[0].SubtitleDecoder.Should().BeSameAs(subtitle);
        }

        /// <summary>组顺序由解封装器注册序决定，与解码器的注册序无关。</summary>
        /// <remarks>
        /// 回退顺位必须是用户（DI 注册方）声明的顺序。若按解码器集合的顺序产组，
        /// 调整一次解码器注册就会悄悄改变回退优先级。
        /// </remarks>
        [Fact]
        public void Group_FollowsDemuxerRegistrationOrder()
        {
            var groups = BackendGrouping.Group(
                [new BetaDemuxerFactory(), new AlphaDemuxerFactory()],
                [new VideoFakes.AlphaDecoderFactory(), new VideoFakes.BetaDecoderFactory()],
                [],
                []);

            groups.Select(g => g.Name).Should().Equal("Beta", "Alpha");
        }

        /// <summary>两路解码后端都缺席的后端组不产出——它连一路能力都承载不了。</summary>
        [Fact]
        public void Group_BackendWithoutAnyDecoder_IsSkipped()
        {
            var groups = BackendGrouping.Group(
                [new GammaDemuxerFactory()],
                [],
                [],
                []);

            groups.Should().BeEmpty();
        }

        /// <summary>只有音频解码后端时仍产出组：纯音频装配是合法组合。</summary>
        [Fact]
        public void Group_AudioOnlyBackend_IsProduced()
        {
            var audio = new AudioFakes.AlphaDecoderFactory();

            var groups = BackendGrouping.Group([new AlphaDemuxerFactory()], [], [audio], []);

            groups.Should().ContainSingle();
            groups[0].VideoDecoder.Should().BeNull();
            groups[0].AudioDecoder.Should().BeSameAs(audio);
        }

        /// <summary>只有视频解码后端时仍产出组：纯视频装配（无声画面）是合法组合。</summary>
        [Fact]
        public void Group_VideoOnlyBackend_IsProduced()
        {
            var video = new VideoFakes.AlphaDecoderFactory();

            var groups = BackendGrouping.Group([new AlphaDemuxerFactory()], [video], [], []);

            groups.Should().ContainSingle();
            groups[0].VideoDecoder.Should().BeSameAs(video);
            groups[0].AudioDecoder.Should().BeNull();
        }

        /// <summary>解封装器没有同名解码器时，与首个注册的解码后端组合。</summary>
        /// <remarks>
        /// <para>容器层与解码层正交：解封装只产压缩 packet，任何解码器都能消费。
        /// 若这里要求必须同名，只注册 demuxer 的纯托管后端会永久不可用。</para>
        /// <para>此时第二个解码器并未因此消失——它没有同名解封装器、也不是兜底用的首个解码器，
        /// 按独立后端规则另起一组，所以这里得到两组而不是一组。</para>
        /// </remarks>
        [Fact]
        public void Group_DemuxerWithoutSameName_UsesFirstDecoder()
        {
            var firstVideo = new VideoFakes.BetaDecoderFactory();
            var secondVideo = new VideoFakes.AlphaDecoderFactory();

            var groups = BackendGrouping.Group(
                [new GammaDemuxerFactory()],
                [firstVideo, secondVideo],
                [],
                []);

            groups.Select(g => g.Name).Should().Equal("Gamma", "Alpha");
            groups[0].VideoDecoder.Should().BeSameAs(firstVideo);
            groups[1].VideoDecoder.Should().BeSameAs(secondVideo);
        }

        /// <summary>独立注册的视频解码后端（无同名解封装器）追加为候选组，复用首个解封装器。</summary>
        /// <remarks>
        /// 若不追加，这类后端的失败会被「首个解码后端」兜底逻辑吸收，
        /// 表现成所有解封装组一起失败，且它自己永远没有机会被尝试。
        /// </remarks>
        [Fact]
        public void Group_StandaloneVideoDecoder_AppendedWithFirstDemuxer()
        {
            var demuxer = new AlphaDemuxerFactory();
            var standalone = new VideoFakes.DeltaDecoderFactory();

            var groups = BackendGrouping.Group([demuxer], [new VideoFakes.AlphaDecoderFactory(), standalone], [], []);

            groups.Select(g => g.Name).Should().Equal("Alpha", "Delta");
            groups[1].Demuxer.Should().BeSameAs(demuxer);
            groups[1].VideoDecoder.Should().BeSameAs(standalone);
        }

        /// <summary>独立注册的音频解码后端同样追加为候选组，且不因同名视频组已存在而重复产组。</summary>
        [Fact]
        public void Group_StandaloneAudioDecoder_AppendedOnceWithFirstDemuxer()
        {
            var demuxer = new AlphaDemuxerFactory();
            var standalone = new AudioFakes.EpsilonDecoderFactory();

            var groups = BackendGrouping.Group([demuxer], [], [new AudioFakes.AlphaDecoderFactory(), standalone], []);

            groups.Select(g => g.Name).Should().Equal("Alpha", "Epsilon");
            groups[1].Demuxer.Should().BeSameAs(demuxer);
            groups[1].AudioDecoder.Should().BeSameAs(standalone);
        }

        /// <summary>首个注册的解码后端不重复追加为独立组——它已经被用作各组的兜底。</summary>
        /// <remarks>
        /// 这条是「独立后端追加」规则的边界。首个解码器是兜底来源，
        /// 再单独产一组会得到一个 demuxer 与 decoder 都重复的候选组，白白多试一次。
        /// </remarks>
        [Fact]
        public void Group_FirstDecoderIsNotAppendedAsStandalone()
        {
            var groups = BackendGrouping.Group(
                [new AlphaDemuxerFactory()],
                [new VideoFakes.AlphaDecoderFactory()],
                [],
                []);

            groups.Select(g => g.Name).Should().Equal("Alpha");
        }

        /// <summary>没有任何解封装器时不产出独立组——独立组要复用首个 demuxer，没有可复用对象。</summary>
        [Fact]
        public void Group_WithoutDemuxer_ProducesNothing()
        {
            var groups = BackendGrouping.Group([], [new VideoFakes.DeltaDecoderFactory()], [new AudioFakes.EpsilonDecoderFactory()], []);

            groups.Should().BeEmpty();
        }

        /// <summary>字幕工厂的后缀最先剥离，保证与同后端 demuxer 推导出同一个名字。</summary>
        /// <remarks>
        /// SubtitleDecoderFactory 同时以 DecoderFactory 结尾。若先剥 DecoderFactory，
        /// 名字会变成 AlphaSubtitle，与 demuxer 的 Alpha 对不上，字幕会永远配不进去。
        /// </remarks>
        [Fact]
        public void NameOf_SubtitleFactory_StripsLongestMatchingSuffix()
        {
            BackendGrouping.NameOf(new AlphaSubtitleDecoderFactory()).Should().Be("Alpha");
            BackendGrouping.NameOf(new AlphaDemuxerFactory()).Should().Be("Alpha");
            BackendGrouping.NameOf(new VideoFakes.AlphaDecoderFactory()).Should().Be("Alpha");
        }

        /// <summary>只有 Factory 后缀的类型也剥到只剩后端名。</summary>
        [Fact]
        public void NameOf_PlainFactory_StripsFactorySuffix()
        {
            BackendGrouping.NameOf(new PlainFactory()).Should().Be("Plain");
        }

        /// <summary>不带任何已知后缀的类型名原样返回，不误伤。</summary>
        [Fact]
        public void NameOf_WithoutKnownSuffix_ReturnsTypeName()
        {
            BackendGrouping.NameOf(new object()).Should().Be("Object");
        }

        /// <summary>真实 FFmpeg 工厂命名应归一到同一个后端名，并与其解封装器成组。</summary>
        [Fact]
        public void Group_RealStyleFFmpegNames_PairsDemuxerWithVideoDecoder()
        {
            var demuxer = new FFmpegDemuxerFactory();
            var video = new VideoFakes.FFmpegVideoDecoderFactory();

            var groups = BackendGrouping.Group([demuxer], [video], [], []);

            groups.Should().ContainSingle();
            groups[0].Name.Should().Be("FFmpeg");
            groups[0].Demuxer.Should().BeSameAs(demuxer);
            groups[0].VideoDecoder.Should().BeSameAs(video);
        }

        /// <summary>MediaFoundation 短实现名应归一到公开后端名，且不跨后端错配。</summary>
        [Fact]
        public void Group_RealStyleMfNames_UsesPublicBackendName()
        {
            var mfDemuxer = new MFDemuxerFactory();
            var mfVideo = new VideoFakes.MFVideoDecoderFactory();
            var ffmpegDemuxer = new FFmpegDemuxerFactory();
            var ffmpegVideo = new VideoFakes.FFmpegVideoDecoderFactory();

            var groups = BackendGrouping.Group(
                [mfDemuxer, ffmpegDemuxer],
                [mfVideo, ffmpegVideo],
                [],
                []);

            groups.Select(g => g.Name).Should().Equal("MediaFoundation", "FFmpeg");
            groups[0].VideoDecoder.Should().BeSameAs(mfVideo);
            groups[1].VideoDecoder.Should().BeSameAs(ffmpegVideo);
            BackendGrouping.IndexOfName(groups, "MediaFoundation").Should().Be(0);
        }

        /// <summary>扁平名字的替身：只验证 Factory 后缀剥离。</summary>
        private sealed class PlainFactory
        {
        }

        /// <summary>按名查找返回其在回退顺位中的索引。</summary>
        [Fact]
        public void IndexOfName_RegisteredName_ReturnsItsIndex()
        {
            var groups = BackendGrouping.Group(
                [new BetaDemuxerFactory(), new AlphaDemuxerFactory()],
                [new VideoFakes.AlphaDecoderFactory()],
                [],
                []);

            BackendGrouping.IndexOfName(groups, "Alpha").Should().Be(1);
            BackendGrouping.IndexOfName(groups, "Beta").Should().Be(0);
        }

        /// <summary>按名查找不区分大小写。</summary>
        [Fact]
        public void IndexOfName_DifferentCase_StillMatches()
        {
            var groups = BackendGrouping.Group(
                [new AlphaDemuxerFactory()],
                [new VideoFakes.AlphaDecoderFactory()],
                [],
                []);

            BackendGrouping.IndexOfName(groups, "aLpHa").Should().Be(0);
        }

        /// <summary>未注册的名字、空名字、null 均返回 -1，不抛异常。</summary>
        [Theory]
        [InlineData("Nonexistent")]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData(null)]
        public void IndexOfName_Unmatched_ReturnsMinusOne(string? name)
        {
            var groups = BackendGrouping.Group(
                [new AlphaDemuxerFactory()],
                [new VideoFakes.AlphaDecoderFactory()],
                [],
                []);

            BackendGrouping.IndexOfName(groups, name).Should().Be(-1);
        }
    }
}
