using AwesomeAssertions;
using LingFan.Media.Composition;
using LingFan.Media.Extensions;

namespace LingFan.Media.Extensions.Tests.Stubs
{
    /// <summary>
    /// 不支持后端桩的单元测试。
    /// </summary>
    /// <remarks>
    /// <para>桩的全部价值在于失败时机：注册期抛，调用方在装配阶段就知道这个后端没有；
    /// 若做成「注册成功、播放时才抛」，问题会推迟到用户点了播放之后，而那时现场
    /// 与「我在启动代码里写了 AddGStreamer()」已经没有联系。</para>
    /// <para>用例因此不只断言抛异常，还断言异常文案指向替代方案——装配失败时最需要知道下一步该用什么。</para>
    /// </remarks>
    public sealed class BackendStubsTests
    {
        /// <summary>注册 GStreamer 立即失败，且错误信息指向可用替代后端。</summary>
        [Fact]
        public void AddGStreamer_AlwaysThrowsAtRegistrationTime()
        {
            var builder = NewBuilder();

            var act = () => builder.AddGStreamer();

            act.Should().Throw<NotSupportedException>()
                .WithMessage("*GStreamer*FFmpeg*VLC*");
        }

        /// <summary>注册 WebRTC 立即失败，且错误信息说明不在范围内并给出替代。</summary>
        [Fact]
        public void AddWebRTC_AlwaysThrowsAtRegistrationTime()
        {
            var builder = NewBuilder();

            var act = () => builder.AddWebRTC();

            act.Should().Throw<NotSupportedException>()
                .WithMessage("*WebRTC*");
        }

        /// <summary>即使传入配置回调也照样失败——配置不能把不支持变成支持。</summary>
        /// <remarks>
        /// 允许「带配置时放过」会让桩变成半个实现：调用方以为配好就能用，
        /// 实际仍然一次也没注册。
        /// </remarks>
        [Fact]
        public void AddGStreamer_WithConfigureCallback_StillThrows()
        {
            var builder = NewBuilder();
            var configured = false;

            var act = () => builder.AddGStreamer(_ => configured = true);

            act.Should().Throw<NotSupportedException>();
            configured.Should().BeFalse();
        }

        /// <summary>失败时不在服务集合里留下任何注册痕迹。</summary>
        /// <remarks>
        /// 若先注册再抛，调用方 catch 住异常继续跑，会得到一个「声称有此后端」但实际不可用的容器。
        /// </remarks>
        [Fact]
        public void AddGStreamer_LeavesNoRegistrationsBehind()
        {
            var builder = NewBuilder();
            var before = builder.Services.Count;

            try
            {
                builder.AddGStreamer();
            }
            catch (NotSupportedException)
            {
            }

            builder.Services.Count.Should().Be(before);
        }

        /// <summary>桩选项类型保留默认值，供既有调用方编译通过。</summary>
        /// <remarks>
        /// 选项类型之所以还在，是因为公开 API 的签名里有它。删除会破坏源码兼容，
        /// 但保留就要保证默认值与真实后端一致（默认开硬件解码）。
        /// </remarks>
        [Fact]
        public void StubOptions_KeepRealisticDefaults()
        {
            var gstreamer = new GStreamerOptions();
            var webrtc = new WebRTCOptions();

            gstreamer.EnableHardwareDecode.Should().BeTrue();
            gstreamer.PluginPath.Should().BeNull();
            webrtc.EnableHardwareDecode.Should().BeTrue();
        }

        /// <summary>构造一个可用于调用扩展方法的最小构建器。</summary>
        private static MediaBuilder NewBuilder()
            => new ServiceCollection().AddLingFanMedia();
    }
}
