using AwesomeAssertions;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;

namespace LingFan.Media.Outputs.Wasapi.Tests;

/// <summary>
/// WASAPI 真实设备探针：Submit 端到端契约（采样率对称校验、持续初始化失败上报）。
/// </summary>
/// <remarks>
/// <para>仅 Windows + 有音频端点时运行；CI 运行器通常无声卡，默认跳过。
/// 置 <see cref="RequiredVariable"/>=1 时环境缺席直接失败（本机探针运行不允许静默跳过）。</para>
/// <para>探针不实际出声：不 arm preroll、不 Resume，写入的 PCM 留在设备缓冲不启动引擎。</para>
/// </remarks>
public sealed class DeviceProbeTests
{
    /// <summary>置 1 表示设备/平台缺席时测试必须失败而不是跳过。</summary>
    public const string RequiredVariable = "LINGFAN_WASAPI_DEVICE_REQUIRED";

    /// <summary>
    /// 帧采样率与设备配置不匹配时 Submit 抛 ArgumentException；匹配的帧正常提交（对称控制）。
    /// </summary>
    [Fact]
    public async Task Submit_SampleRateMismatch_Throws()
    {
        RequireWindowsAudioDevice();
        await using var output = new WasapiOutput(new WasapiOptions(), NullLogger<WasapiOutput>.Instance);
        await output.InitializeAsync(TestContext.Current.CancellationToken);
        output.Initialize(48000, 2);

        // 100 样本 x 2 声道 x S16 = 400 字节；采样率 44100 与设备 48000 不匹配
        var mismatched = new AudioFrame(new byte[400], 44100, 2, SampleFormat.S16,
            TimeSpan.Zero, TimeSpan.FromMilliseconds(10), 100);
        var act = () => output.Submit(mismatched);
        act.Should().Throw<ArgumentException>();

        var matched = new AudioFrame(new byte[400], 48000, 2, SampleFormat.S16,
            TimeSpan.Zero, TimeSpan.FromMilliseconds(10), 100);
        output.Submit(matched); // 配置一致：正常写入设备缓冲（不启动引擎，无声）
    }

    /// <summary>
    /// 惰性初始化持续失败：阈值内静默丢帧（瞬时自愈路径），达阈值经 Submit 异常通道上报，
    /// 锁定后后续帧持续上报（不再无限静默丢帧）。
    /// </summary>
    [Fact]
    public async Task Submit_PersistentLazyInitFailure_SurfacesAfterThreshold()
    {
        RequireWindowsAudioDevice();
        // 独占模式 + 1Hz：任何设备都不支持，初始化必然持续失败。
        // 共享模式的 AUTOCONVERTPCM 会接受任意采样率，构造不出持续失败。
        var options = new WasapiOptions { ExclusiveMode = true };
        await using var output = new WasapiOutput(options, NullLogger<WasapiOutput>.Instance);
        await output.InitializeAsync(TestContext.Current.CancellationToken);
        // 刻意不 Initialize：让 Submit 走惰性初始化路径

        static AudioFrame BadFrame() => new(new byte[4], 1, 2, SampleFormat.S16,
            TimeSpan.Zero, TimeSpan.FromMilliseconds(1), 2);

        // 首帧：瞬时失败路径，静默丢帧（Submit 正常返回）
        output.Submit(BadFrame());

        // 持续失败必须在有限帧内上报（不允许无限静默丢帧）
        int surfacedAt = -1;
        for (int i = 2; i <= 10; i++)
        {
            try
            {
                output.Submit(BadFrame());
            }
            catch (Exception)
            {
                surfacedAt = i;
                break;
            }
        }
        surfacedAt.Should().BePositive("持续初始化失败必须在有限帧内经 Submit 异常通道上报");

        // 锁定 fail-closed：后续帧持续上报同一故障
        var act = () => output.Submit(BadFrame());
        act.Should().Throw<Exception>();
    }

    /// <summary>平台/端点门控：非 Windows 或无音频端点时跳过；REQUIRED=1 时缺席即失败。</summary>
    private static void RequireWindowsAudioDevice()
    {
        if (!OperatingSystem.IsWindows())
            SkipOrThrow("WASAPI 仅 Windows 可用，本平台跳过。");

        // 用一次性实例探测端点可用性（InitializeAsync 内部同步完成设备枚举，无 I/O 可 await）
        using var probe = new WasapiOutput(new WasapiOptions(), NullLogger<WasapiOutput>.Instance);
        try
        {
            probe.InitializeAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            SkipOrThrow($"无可用音频端点（CI 运行器通常无声卡）：{ex.Message}");
        }
    }

    private static void SkipOrThrow(string reason)
    {
        if (string.Equals(Environment.GetEnvironmentVariable(RequiredVariable), "1", StringComparison.Ordinal))
            throw new InvalidOperationException(reason);
        Assert.Skip(reason);
    }
}
