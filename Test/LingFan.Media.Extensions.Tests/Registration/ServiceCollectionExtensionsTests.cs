using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Composition;
using LingFan.Media.Core;
using LingFan.Media.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LingFan.Media.Extensions.Tests.Registration
{
    /// <summary>
    /// 组合根 DI 注册面的单元测试。
    /// </summary>
    /// <remarks>
    /// <para>注册面是本库唯一靠「约定」而非编译器保证的部分：契约接口在 Abstractions，
    /// 实现散在各模块，接线全在 <see cref="ServiceCollectionExtensions.AddLingFanMedia"/>。
    /// 漏一行不会编译失败，只会让某次解析在运行时抛「No service registered」，
    /// 而那条堆栈离漏掉的那行注册很远。</para>
    /// <para>用例因此按「解析得出来吗 / 是不是同一个实例 / 缺省时是否真的没注册」三类断言，
    /// 把接线契约钉成可执行的事实。</para>
    /// </remarks>
    public sealed class ServiceCollectionExtensionsTests
    {
        /// <summary>核心服务全部可解析，且都是声明中的生命周期。</summary>
        [Fact]
        public void AddLingFanMedia_ResolvesCoreServices()
        {
            using var provider = BuildProvider();

            provider.GetService<IMediaStreamFactory>().Should().NotBeNull();
            provider.GetService<IFormatDetector>().Should().NotBeNull();
            provider.GetService<ICodecRegistry>().Should().NotBeNull();
            provider.GetService<IMediaPlayerFactory>().Should().NotBeNull();
        }

        /// <summary>同一个回退调度器实例同时充当播放器工厂与后端检视注册表。</summary>
        /// <remarks>
        /// 两个契约指向同一对象是硬要求：注册成两个实例会得到两份回退记忆，
        /// 「命中过就直连」的语义直接失效，且现象是「有时快有时慢」，极难定位。
        /// </remarks>
        [Fact]
        public void AddLingFanMedia_PlayerFactoryAndBackendRegistry_AreSameInstance()
        {
            using var provider = BuildProvider();

            var factory = provider.GetRequiredService<IMediaPlayerFactory>();
            var registry = provider.GetRequiredService<IBackendRegistry>();

            registry.Should().BeSameAs(factory);
        }

        /// <summary>核心服务是单例：重复解析返回同一实例。</summary>
        [Fact]
        public void AddLingFanMedia_CoreServices_AreSingletons()
        {
            using var provider = BuildProvider();

            provider.GetRequiredService<IMediaStreamFactory>()
                .Should().BeSameAs(provider.GetRequiredService<IMediaStreamFactory>());
            provider.GetRequiredService<ICodecRegistry>()
                .Should().BeSameAs(provider.GetRequiredService<ICodecRegistry>());
        }

        /// <summary>播放器是瞬态：每次解析都是新对象。</summary>
        /// <remarks>
        /// 播放器持有设备与解码会话，共享一个实例会让「两个窗口各播一片」变成互相抢声道。
        /// </remarks>
        [Fact]
        public void AddLingFanMedia_Player_IsTransient()
        {
            using var provider = BuildProvider();

            var first = provider.GetRequiredService<IMediaPlayer>();
            var second = provider.GetRequiredService<IMediaPlayer>();

            first.Should().NotBeSameAs(second);
        }

        /// <summary>没有任何后端注册时不预先塞一个默认后端，Open 才报后端不支持。</summary>
        /// <remarks>
        /// 「默认注册一个解封装器」看起来更友好，实则会让后端选择失去意义：
        /// 回退清单里永远有个可能根本编不出来的假项。
        /// </remarks>
        [Fact]
        public void AddLingFanMedia_WithoutBackendExtensions_RegistersNoDemuxer()
        {
            using var provider = BuildProvider();

            provider.GetServices<IMediaDemuxerFactory>().Should().BeEmpty();
            provider.GetServices<IVideoDecoderFactory>().Should().BeEmpty();
            provider.GetServices<IAudioDecoderFactory>().Should().BeEmpty();
        }

        /// <summary>未注册后端时后端清单为空，而不是抛异常。</summary>
        [Fact]
        public void AddLingFanMedia_WithoutBackends_BackendListIsEmpty()
        {
            using var provider = BuildProvider();

            provider.GetRequiredService<IBackendRegistry>().Backends.Should().BeEmpty();
        }

        /// <summary>宿主配置的默认音量经 IOptions 传给核心播放器选项。</summary>
        /// <remarks>
        /// 这条链路横跨三层（组合根 → 契约层选项 → Core 工厂）。断在任何一处，
        /// 宿主设的初始音量都会被静默丢弃，而默认音量正好是 1.0，听不出区别。
        /// </remarks>
        [Fact]
        public void AddLingFanMedia_ConfigureAction_FlowsDefaultVolumeToPlayerOptions()
        {
            using var provider = BuildProvider(o => o.DefaultVolume = 0.4f);

            var options = provider.GetRequiredService<IOptions<MediaPlayerOptions>>().Value;

            options.DefaultVolume.Should().Be(0.4f);
        }

        /// <summary>全局配置对象被复制进 IOptions，后续改动原对象不再影响已注册的值。</summary>
        /// <remarks>
        /// 复制而非引用是有意的：宿主常在配置后继续持有并修改该对象，
        /// 若容器里存的是同一个引用，配置值会随宿主后续改动漂移。
        /// </remarks>
        [Fact]
        public void AddLingFanMedia_CopiesOptionsInsteadOfSharingReference()
        {
            var options = new MediaOptions { DefaultVolume = 0.2f, PreferredBackend = "FFmpeg" };

            using var provider = BuildProvider(options);
            options.DefaultVolume = 0.9f;
            options.PreferredBackend = "VLC";

            var bound = provider.GetRequiredService<IOptions<MediaOptions>>().Value;

            bound.DefaultVolume.Should().Be(0.2f);
            bound.PreferredBackend.Should().Be("FFmpeg");
        }

        /// <summary>注册 Lazy 解析支持后，后端类型可被延迟解析。</summary>
        /// <remarks>
        /// 这是「注册一个后端不等于马上要它的原生库」的实现基础：
        /// 构造 Lazy 时不碰容器，只有访问 Value 才解析。
        /// </remarks>
        [Fact]
        public void AddLingFanMedia_RegistersLazySupport()
        {
            using var provider = BuildProvider();

            var lazy = provider.GetRequiredService<Lazy<IMediaStreamFactory>>();

            lazy.IsValueCreated.Should().BeFalse();
            lazy.Value.Should().NotBeNull();
            lazy.IsValueCreated.Should().BeTrue();
        }

        /// <summary>扩展方法返回可用于链式注册的构建器，且服务集合与配置已就位。</summary>
        [Fact]
        public void AddLingFanMedia_ReturnsUsableBuilder()
        {
            var services = new ServiceCollection();

            var builder = services.AddLingFanMedia(o => o.EnableHardwareDecode = false);

            builder.Services.Should().BeSameAs(services);
            builder.Options.EnableHardwareDecode.Should().BeFalse();
        }

        /// <summary>服务集合为 null 时立即失败。</summary>
        [Fact]
        public void AddLingFanMedia_NullServices_Throws()
        {
            IServiceCollection? services = null;

            var act = () => services!.AddLingFanMedia();

            act.Should().Throw<ArgumentNullException>();
        }

        /// <summary>以配置对象重载调用时 null 立即失败。</summary>
        [Fact]
        public void AddLingFanMedia_NullOptions_Throws()
        {
            var services = new ServiceCollection();

            var act = () => services.AddLingFanMedia((MediaOptions)null!);

            act.Should().Throw<ArgumentNullException>();
        }

        /// <summary>平台注册器未设置时应用是无操作，不抛也不注册任何东西。</summary>
        /// <remarks>
        /// 这是共享层（桌面）与平台入口（Android）之间的钩子。桌面场景没有平台后端，
        /// 钩子为空是常态，必须在无操作下也能继续构建。
        /// </remarks>
        [Fact]
        public void ApplyPlatformRegistrar_WithoutRegistrar_IsNoOp()
        {
            var builder = new ServiceCollection().AddLingFanMedia();
            var before = builder.Services.Count;

            MediaBuilderPlatformRegistrar.PlatformRegistrar = null;
            var returned = builder.ApplyPlatformRegistrar();

            returned.Should().BeSameAs(builder);
            builder.Services.Count.Should().Be(before);
        }

        /// <summary>设置了平台注册器时按其内容注册，并返回同一构建器以继续链式调用。</summary>
        [Fact]
        public void ApplyPlatformRegistrar_WithRegistrar_InvokesIt()
        {
            var builder = new ServiceCollection().AddLingFanMedia();
            MediaBuilder? received = null;
            MediaBuilderPlatformRegistrar.PlatformRegistrar = b =>
            {
                received = b;
                b.Services.AddSingleton<ICodecRegistry, CodecRegistry>();
            };

            try
            {
                builder.ApplyPlatformRegistrar();

                received.Should().BeSameAs(builder);
                builder.Services.Should().Contain(d => d.ServiceType == typeof(ICodecRegistry));
            }
            finally
            {
                MediaBuilderPlatformRegistrar.PlatformRegistrar = null;
            }
        }

        /// <summary>构造一个配置齐全的服务提供者。</summary>
        /// <remarks>
        /// 核心工厂在解析时要求 <see cref="ILoggerFactory"/> 就位——日志由宿主应用负责注册，
        /// 库本身只依赖日志抽象。测试因此显式补齐这一项，模拟宿主的最小可用装配。
        /// </remarks>
        private static ServiceProvider BuildProvider(Action<MediaOptions>? configure = null)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddLingFanMedia(configure);
            return services.BuildServiceProvider();
        }

        /// <summary>以配置对象重载构造服务提供者。</summary>
        private static ServiceProvider BuildProvider(MediaOptions options)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddLingFanMedia(options);
            return services.BuildServiceProvider();
        }
    }
}
