using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Playback.Tests.Fakes;
using AudioFakes = LingFan.Media.Playback.Tests.Fakes.Audio;
using VideoFakes = LingFan.Media.Playback.Tests.Fakes.Video;

namespace LingFan.Media.Playback.Tests.Fallback
{
    /// <summary>
    /// 后端回退调度器工厂的单元测试。
    /// </summary>
    /// <remarks>
    /// <para>工厂本身不做回退决策，但它决定了「回退能不能跑起来」：后端清单从 DI 解析、
    /// 记忆字典挂在工厂实例上（单例，跨播放共享）。这两件事错一处，回退要么空转、
    /// 要么每次播放都从零重试。</para>
    /// <para>用例盯住三件：核心 composer 缺失必须当场失败、后端清单只构建一次、
    /// 记忆字典按源标识与格式两组键各自独立。</para>
    /// </remarks>
    public sealed class BackendFallbackMediaPlayerFactoryTests
    {
        /// <summary>缺少 keyed composer 时构造即失败，不留下半个工厂。</summary>
        /// <remarks>
        /// composer 是唯一真正创建 Session 的地方。允许构造成功会让失败推迟到第一次打开，
        /// 那时现场离「DI 注册漏了一行」已经很远。
        /// </remarks>
        [Fact]
        public void Constructor_WithoutComposer_Throws()
        {
            var provider = new FakeServiceProvider();
            provider.AddFactories<IMediaDemuxerFactory>(new AlphaDemuxerFactory());

            var act = () => new BackendFallbackMediaPlayerFactory(provider);

            act.Should().Throw<InvalidOperationException>().WithMessage("*composer*");
        }

        /// <summary>Create 返回尚未打开的播放器，后端选择推迟到 OpenAsync。</summary>
        [Fact]
        public void Create_ReturnsUnopenedPlayer()
        {
            var fixture = new Fixture();

            using var player = fixture.CreateFactory().Create();

            player.Should().BeOfType<FallbackMediaPlayer>();
            player.State.Should().Be(MediaState.Stopped);
            fixture.Composer.Created.Should().BeEmpty();
        }

        /// <summary>显式指定后端组的 Create 直接委托核心 composer，不经过回退。</summary>
        /// <remarks>
        /// 这条路径供高级调用方手动组合后端。若它偷偷回退或改写参数，
        /// 调用方指定的后端会被静默替换成别的。
        /// </remarks>
        [Fact]
        public void CreateWithExplicitBackends_DelegatesToComposer()
        {
            var fixture = new Fixture();
            var demuxer = new AlphaDemuxerFactory();
            var video = new VideoFakes.AlphaDecoderFactory();
            var audio = new AudioFakes.AlphaDecoderFactory();

            using var player = fixture.CreateFactory().Create(demuxer, video, audio);

            fixture.Composer.ExplicitCreateCount.Should().Be(1);
            fixture.Composer.Requests.Should().ContainSingle();
            fixture.Composer.Requests[0].Demuxer.Should().BeSameAs(demuxer);
            fixture.Composer.Requests[0].VideoDecoder.Should().BeSameAs(video);
            fixture.Composer.Requests[0].AudioDecoder.Should().BeSameAs(audio);
        }

        /// <summary>后端清单按解封装器注册顺序排列，注册顺序即回退顺位。</summary>
        [Fact]
        public void Backends_FollowDemuxerRegistrationOrder()
        {
            var fixture = new Fixture(registerBetaFirst: true);

            fixture.CreateFactory().Backends.Select(b => b.Name).Should().Equal("Beta", "Alpha");
        }

        /// <summary>后端清单只构建一次，重复访问返回同一实例。</summary>
        /// <remarks>
        /// 每次访问都重建会让分组变成一次 O(n) 分配，且调用方拿到的清单不再稳定。
        /// </remarks>
        [Fact]
        public void Backends_SecondAccess_ReturnsSameInstance()
        {
            var factory = new Fixture().CreateFactory();

            var first = factory.Backends;
            var second = factory.Backends;

            first.Should().BeSameAs(second);
        }

        /// <summary>后端清单满足只读接口，可从外部当作 IBackendRegistry 检视。</summary>
        [Fact]
        public void Backends_IsExposedThroughRegistryInterface()
        {
            var factory = new Fixture().CreateFactory();

            IBackendRegistry registry = factory;

            registry.Backends.Should().HaveCount(1);
        }

        /// <summary>源标识记忆与格式记忆是两组独立字典，写一组不影响另一组。</summary>
        /// <remarks>
        /// 两者命中条件不同：源记忆对同一文件生效，格式记忆对同容器同编码的任意文件生效。
        /// 混成一组会让换文件后命中错误后端。
        /// </remarks>
        [Fact]
        public void Caches_SourceAndFormat_AreIndependent()
        {
            var factory = new Fixture().CreateFactory();

            factory.Cache["a.mp4"] = 0;
            factory.FormatCache[new FormatKey(ContainerFormat.MP4, VideoCodec.H264)] = 1;

            factory.Cache.Should().ContainKey("a.mp4").WhoseValue.Should().Be(0);
            factory.FormatCache.Should().ContainKey(new FormatKey(ContainerFormat.MP4, VideoCodec.H264))
                .WhoseValue.Should().Be(1);
            factory.Cache.Should().HaveCount(1);
            factory.FormatCache.Should().HaveCount(1);
        }

        /// <summary>同容器不同编码的格式记忆互不覆盖。</summary>
        [Fact]
        public void FormatCache_DifferentCodecs_KeepSeparateEntries()
        {
            var factory = new Fixture().CreateFactory();
            var h264 = new FormatKey(ContainerFormat.MP4, VideoCodec.H264);
            var h265 = new FormatKey(ContainerFormat.MP4, VideoCodec.H265);

            factory.FormatCache[h264] = 0;
            factory.FormatCache[h265] = 1;

            factory.FormatCache.Should().HaveCount(2);
            factory.FormatCache[h264].Should().Be(0);
            factory.FormatCache[h265].Should().Be(1);
        }

        /// <summary>用例装配：两个后端按需注册，可切换注册顺序。</summary>
        private sealed class Fixture
        {
            public Fixture(bool registerBetaFirst = false, string? preferredBackend = null)
            {
                Provider = new FakeServiceProvider();

                if (registerBetaFirst)
                {
                    Provider.AddFactories<IMediaDemuxerFactory>(new BetaDemuxerFactory(), new AlphaDemuxerFactory());
                }
                else
                {
                    Provider.AddFactories<IMediaDemuxerFactory>(new AlphaDemuxerFactory());
                }

                Provider.AddFactories<IVideoDecoderFactory>(new VideoFakes.AlphaDecoderFactory());
                Provider.AddFactories<IAudioDecoderFactory>(new AudioFakes.AlphaDecoderFactory());
                Provider.AddFactories<ISubtitleDecoderFactory>();
                Provider.AddKeyed(typeof(IMediaPlayerFactory), "composer", Composer);
                PreferredBackend = preferredBackend;
            }

            public FakeServiceProvider Provider { get; }

            public string? PreferredBackend { get; }

            /// <summary>默认后端都能打开；用例可改写以制造失败。</summary>
            public FakeComposerFactory Composer { get; } = new()
            {
                Selector = demuxer => new FakeMediaPlayer(BackendGrouping.NameOf(demuxer)),
            };

            public BackendFallbackMediaPlayerFactory CreateFactory()
                => new(Provider, loggerFactory: null, new FakeStreamFactory(), new FakeFormatDetector(), PreferredBackend);
        }
    }
}
