namespace LingFan.Media.MauiProbe;

/// <summary>
/// 探针应用：单窗口、单页面（零拷贝上屏探针页）。
/// </summary>
/// <remarks>
/// <para><b>为什么不用 Shell</b>：Shell 的 <c>ContentTemplate</c> 要求页面有无参构造，
/// 而探针页需要注入 <see cref="IServiceProvider"/>（媒体管线）。直接建窗口更简单，
/// 也避免 Shell 导航层在探针里制造额外变量。</para>
/// <para><b>App 的构造注入</b>：MAUI 从 <c>UseMauiApp&lt;App&gt;()</c> 构建 App 时会走 DI 解析，
/// 因此这里可以直接要求 <see cref="IServiceProvider"/>。</para>
/// </remarks>
public partial class App : Application
{
    private readonly IServiceProvider _services;

    /// <summary>构造应用。</summary>
    /// <param name="services">应用服务容器。</param>
    public App(IServiceProvider services)
    {
        InitializeComponent();
        _services = services;
    }

    /// <inheritdoc />
    protected override Window CreateWindow(IActivationState? activationState)
    {
        return new Window(new MainPage(_services))
        {
            Title = "LingFan.Media MAUI 零拷贝探针",
        };
    }
}
