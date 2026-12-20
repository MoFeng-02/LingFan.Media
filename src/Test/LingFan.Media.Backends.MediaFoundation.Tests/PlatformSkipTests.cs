namespace LingFan.Media.Backends.MediaFoundation.Tests;

/// <summary>非 Windows 平台的占位测试：MediaFoundation 仅 Windows 可用，其他平台明确跳过而不是静默通过。</summary>
public sealed class PlatformSkipTests
{
    /// <summary>非 Windows 平台跳过 MediaFoundation 集成测试。</summary>
    [Fact]
    public void MediaFoundationTests_SkippedOnNonWindows()
    {
        Assert.Skip("MediaFoundation 后端仅 Windows 可用，本平台跳过。");
    }
}
