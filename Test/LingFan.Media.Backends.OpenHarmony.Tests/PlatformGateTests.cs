using LingFan.Media.Abstractions;
using LingFan.Media.Backends.OpenHarmony;
using LingFan.Media.Backends.OpenHarmony.Decoders;
using LingFan.Media.Backends.OpenHarmony.Demuxer;
using Microsoft.Extensions.Logging.Abstractions;

namespace LingFan.Media.Backends.OpenHarmony.Tests;

// 平台门控与注册契约判据：非 OHOS 运行时必须显式拒绝（fail-closed），注册本身不触原生。
// 红的时候说明门控被移除（桌面误入原生路径会 DllNotFound 崩溃而非可回退异常）
// 或注册期偷偷触碰原生（违反开箱即用）。
public class PlatformGateTests
{
    private static OpenHarmonyBackend NewBackend()
        => new(new OpenHarmonyOptions(), NullLoggerFactory.Instance);

    [Fact]
    public void RuntimeProbe_OnDesktop_ReturnsFalse()
    {
        // 本测试工程跑在 Windows/Linux 桌面：libc 无 OH_* 符号，探测必须为 false。
        OpenHarmonyRuntime.IsOpenHarmony.Should().BeFalse();
    }

    [Fact]
    public void EnsureOpenHarmony_OnDesktop_ThrowsPlatformNotSupported()
    {
        var act = () => OpenHarmonyRuntime.EnsureOpenHarmony();
        act.Should().Throw<PlatformNotSupportedException>();
    }

    [Fact]
    public async Task DemuxerOpen_OnDesktop_ThrowsPlatformNotSupported()
    {
        var demuxer = new OpenHarmonyDemuxer(NewBackend(), NullLogger<OpenHarmonyDemuxer>.Instance);
        var stream = new TestSupport.MemoryMediaStream(new byte[64]);

        var act = async () => await demuxer.OpenAsync(stream, TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<PlatformNotSupportedException>();
        await demuxer.DisposeAsync();
    }

    [Fact]
    public void VideoDecoderInitialize_OnDesktop_ThrowsPlatformNotSupported()
    {
        var decoder = new OpenHarmonyVideoDecoder(NewBackend(), NullLogger<OpenHarmonyVideoDecoder>.Instance);
        var settings = new VideoSettings { Width = 64, Height = 64 };

        var act = () => decoder.Initialize(VideoCodec.H264, settings);
        act.Should().Throw<PlatformNotSupportedException>();
        decoder.Dispose();
    }

    [Fact]
    public void AudioDecoderInitialize_OnDesktop_ThrowsPlatformNotSupported()
    {
        var decoder = new OpenHarmonyAudioDecoder(NewBackend(), NullLogger<OpenHarmonyAudioDecoder>.Instance);
        var settings = new AudioSettings { SourceSampleRate = 44100, SourceChannels = 2 };

        var act = () => decoder.Initialize(AudioCodec.AAC, settings);
        act.Should().Throw<PlatformNotSupportedException>();
        decoder.Dispose();
    }

    [Fact]
    public void UnsupportedCodec_ThrowsNotSupported_BeforePlatformGateOrder()
    {
        // 平台门控在前：桌面上先抛 PlatformNotSupportedException（不是 NotSupported），
        // 保证回退中间件按平台不可用处理。
        var decoder = new OpenHarmonyVideoDecoder(NewBackend(), NullLogger<OpenHarmonyVideoDecoder>.Instance);
        var act = () => decoder.Initialize(VideoCodec.Unknown, new VideoSettings { Width = 64, Height = 64 });
        act.Should().Throw<PlatformNotSupportedException>();
        decoder.Dispose();
    }

    [Fact]
    public async Task BackendIsSupported_OnDesktop_ReturnsFalse()
    {
        var backend = NewBackend();
        bool supported = await backend.IsSupportedAsync(TestContext.Current.CancellationToken);
        supported.Should().BeFalse();
    }

    [Fact]
    public async Task DecoderDecode_BeforeInitialize_ThrowsInvalidOperation()
    {
        var decoder = new OpenHarmonyVideoDecoder(NewBackend(), NullLogger<OpenHarmonyVideoDecoder>.Instance);
        using var packet = new MediaPacket(0, new byte[4], TimeSpan.Zero, TimeSpan.Zero, true);

        var act = async () => await decoder.DecodeAsync(packet);
        await act.Should().ThrowAsync<InvalidOperationException>();
        decoder.Dispose();
    }

    [Fact]
    public async Task DecoderDispose_IsIdempotent()
    {
        var decoder = new OpenHarmonyVideoDecoder(NewBackend(), NullLogger<OpenHarmonyVideoDecoder>.Instance);
        decoder.Dispose();
        decoder.Dispose(); // 重复释放不抛
        await decoder.DisposeAsync();
    }

    [Fact]
    public void Options_Defaults_PreferHardware()
    {
        new OpenHarmonyOptions().PreferHardwareDecoder.Should().BeTrue();
    }
}