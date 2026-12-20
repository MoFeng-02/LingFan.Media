namespace LingFan.Media.Renderers.OpenGL.Tests;

/// <summary>
/// 软件光栅像素测试的环境门控：仅 Linux + 显式开启时运行。
/// </summary>
/// <remarks>
/// CI 的 Linux 腿启动 Xvfb 并置 <see cref="EnabledVariable"/>=1（防静默跳过）；
/// 本地默认跳过。开启后显示连接失败直接失败而不是跳过。
/// </remarks>
internal static class SoftwareRasterEnvironment
{
    /// <summary>置 1 表示软件光栅像素测试必须真实运行（缺席显示环境时失败而不是跳过）。</summary>
    public const string EnabledVariable = "LINGFAN_SOFTWARE_RASTER_TESTS";

    /// <summary>检查运行条件；不满足时跳过当前测试。</summary>
    public static void RequireSoftwareRaster()
    {
        if (!OperatingSystem.IsLinux())
            Assert.Skip("OpenGL 软件光栅像素测试仅在 Linux（Xvfb + Mesa llvmpipe）运行。");

        if (!string.Equals(Environment.GetEnvironmentVariable(EnabledVariable), "1", StringComparison.Ordinal))
            Assert.Skip($"未置 {EnabledVariable}=1。启动 Xvfb 并设置 DISPLAY 后开启本测试。");
    }
}
