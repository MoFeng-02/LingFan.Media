using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Extensions;

namespace LingFan.Media.Extensions.Tests.Discovery
{
    /// <summary>
    /// 编解码支持表的单元测试。
    /// </summary>
    /// <remarks>
    /// <para>这张表是后端自动选择与能力预检的唯一依据：它说支持、实际不支持，用户会在播放中途看到解码失败；
    /// 它说不支持、实际支持，能让可用格式被无谓拒绝。两种情况都表现为「这台机器放不了这个片」，
    /// 而无从判断是后端的问题还是表的问题。</para>
    /// <para>用例钉住三类事实：每个容器的主选与备选关系、未登记容器的空答、以及视频与音频两张表互不串用。</para>
    /// </remarks>
    public sealed class CodecRegistryTests
    {
        private readonly ICodecRegistry _registry = new CodecRegistry();

        /// <summary>每个已登记容器都能给出默认视频编码，且默认值就是列表首项。</summary>
        /// <remarks>
        /// 首项即默认是有意义的约定：表里第一项是拿到容器时最该先试的那个。
        /// 换成「任取一个」会让不同运行环境试出不同后端，问题无法复现。
        /// </remarks>
        [Fact]
        public void GetDefaultVideoCodec_EveryRegisteredContainer_ReturnsFirstListedEntry()
        {
            _registry.GetDefaultVideoCodec(ContainerFormat.MP4).Should().Be(VideoCodec.H264);
            _registry.GetDefaultVideoCodec(ContainerFormat.MKV).Should().Be(VideoCodec.H264);
            _registry.GetDefaultVideoCodec(ContainerFormat.AVI).Should().Be(VideoCodec.H264);
            _registry.GetDefaultVideoCodec(ContainerFormat.TS).Should().Be(VideoCodec.H264);
            _registry.GetDefaultVideoCodec(ContainerFormat.WebM).Should().Be(VideoCodec.VP9);
            _registry.GetDefaultVideoCodec(ContainerFormat.FLV).Should().Be(VideoCodec.H264);
        }

        /// <summary>每个已登记容器都能给出默认音频编码。</summary>
        [Fact]
        public void GetDefaultAudioCodec_EveryRegisteredContainer_ReturnsFirstListedEntry()
        {
            _registry.GetDefaultAudioCodec(ContainerFormat.MP4).Should().Be(AudioCodec.AAC);
            _registry.GetDefaultAudioCodec(ContainerFormat.MKV).Should().Be(AudioCodec.AAC);
            _registry.GetDefaultAudioCodec(ContainerFormat.AVI).Should().Be(AudioCodec.MP3);
            _registry.GetDefaultAudioCodec(ContainerFormat.TS).Should().Be(AudioCodec.AAC);
            _registry.GetDefaultAudioCodec(ContainerFormat.WebM).Should().Be(AudioCodec.Opus);
            _registry.GetDefaultAudioCodec(ContainerFormat.FLV).Should().Be(AudioCodec.AAC);
        }

        /// <summary>未登记的容器对视频与音频都答「没有默认值」，不是抛异常。</summary>
        /// <remarks>
        /// 未知容器是正常输入（格式探测失败时的兜底路径）。抛异常会把「不认识这个文件」
        /// 升级成「库内部出错」，调用方再也没法区分。
        /// </remarks>
        [Fact]
        public void DefaultCodecs_UnknownContainer_ReturnNull()
        {
            _registry.GetDefaultVideoCodec(ContainerFormat.Unknown).Should().BeNull();
            _registry.GetDefaultAudioCodec(ContainerFormat.Unknown).Should().BeNull();
        }

        /// <summary>未登记容器的编解码支持查询一律答 false。</summary>
        [Fact]
        public void IsCodecSupported_UnknownContainer_ReturnsFalseForAllCodecs()
        {
            foreach (var codec in Enum.GetValues<VideoCodec>())
            {
                _registry.IsCodecSupported(ContainerFormat.Unknown, codec).Should().BeFalse();
            }

            foreach (var codec in Enum.GetValues<AudioCodec>())
            {
                _registry.IsCodecSupported(ContainerFormat.Unknown, codec).Should().BeFalse();
            }
        }

        /// <summary>登记为支持的组合答 true，覆盖每个容器各取一项。</summary>
        [Fact]
        public void IsCodecSupported_ListedCombinations_ReturnsTrue()
        {
            _registry.IsCodecSupported(ContainerFormat.MP4, VideoCodec.AV1).Should().BeTrue();
            _registry.IsCodecSupported(ContainerFormat.MKV, VideoCodec.VP9).Should().BeTrue();
            _registry.IsCodecSupported(ContainerFormat.WebM, VideoCodec.AV1).Should().BeTrue();
            _registry.IsCodecSupported(ContainerFormat.MKV, AudioCodec.FLAC).Should().BeTrue();
            _registry.IsCodecSupported(ContainerFormat.AVI, AudioCodec.PCM).Should().BeTrue();
        }

        /// <summary>容器支持它、但这张表没登记的编码答 false。</summary>
        /// <remarks>
        /// 反过来最容易出错的形态是「这个编码在别的容器支持，就以为处处支持」。
        /// WebM 不支持 H264、MP4 不支持 VP9 都是真实约束，用例把这两个方向都钉住。
        /// </remarks>
        [Fact]
        public void IsCodecSupported_CodecNotListedForContainer_ReturnsFalse()
        {
            _registry.IsCodecSupported(ContainerFormat.WebM, VideoCodec.H264).Should().BeFalse();
            _registry.IsCodecSupported(ContainerFormat.MP4, VideoCodec.VP9).Should().BeFalse();
            _registry.IsCodecSupported(ContainerFormat.AVI, VideoCodec.AV1).Should().BeFalse();
            _registry.IsCodecSupported(ContainerFormat.WebM, AudioCodec.AC3).Should().BeFalse();
            _registry.IsCodecSupported(ContainerFormat.MP4, AudioCodec.Opus).Should().BeFalse();
        }

        /// <summary>视频与音频两张表互不串用：视频查询不会因音频表有同名字符串而误判。</summary>
        /// <remarks>
        /// 两个重载只差参数类型，重载解析出错时编译器会报警，但把音频值塞进视频重载的调用
        /// （例如从动态配置读来一个整数）不会。这里确认两条路径各自走自己的表。
        /// </remarks>
        [Fact]
        public void IsCodecSupported_VideoAndAudioTables_DoNotInterfere()
        {
            _registry.IsCodecSupported(ContainerFormat.MP4, VideoCodec.H264).Should().BeTrue();
            _registry.IsCodecSupported(ContainerFormat.MP4, AudioCodec.AC3).Should().BeTrue();

            _registry.GetDefaultVideoCodec(ContainerFormat.MP4).Should().Be(VideoCodec.H264);
            _registry.GetDefaultAudioCodec(ContainerFormat.MP4).Should().Be(AudioCodec.AAC);
        }

        /// <summary>查询幂等：同一组合重复问结果一致，且不因调用顺序改变。</summary>
        /// <remarks>
        /// 表是静态只读的，但查询方法若意外写回（例如缓存「不支持」），
        /// 就会让第一次的结果污染后续所有调用。
        /// </remarks>
        [Fact]
        public void IsCodecSupported_RepeatedQueries_AreStable()
        {
            var first = _registry.IsCodecSupported(ContainerFormat.MKV, AudioCodec.FLAC);
            var second = _registry.IsCodecSupported(ContainerFormat.MKV, AudioCodec.FLAC);

            first.Should().BeTrue();
            second.Should().Be(first);
            _registry.IsCodecSupported(ContainerFormat.MKV, VideoCodec.H264).Should().BeTrue();
            _registry.IsCodecSupported(ContainerFormat.MKV, AudioCodec.FLAC).Should().Be(first);
        }
    }
}
