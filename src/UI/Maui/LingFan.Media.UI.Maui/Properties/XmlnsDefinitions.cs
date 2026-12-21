using Microsoft.Maui.Controls;

// XAML 命名空间映射：把本程序集的 CLR 命名空间映射到仓库 URL，
// 使用方只需声明 xmlns:media="https://github.com/MoFeng-02/LingFan.Media"，
// 无需再写 clr-namespace 与 assembly。
// URI 须与 Directory.Build.props 的 RepositoryUrl 保持一致（全仓唯一写法）。
// clr-namespace: 写法继续可用，本特性是增量。
[assembly: XmlnsDefinition("https://github.com/MoFeng-02/LingFan.Media", "LingFan.Media.UI.Maui")]

namespace LingFan.Media.UI.Maui;

/// <summary>
/// XAML 命名空间架构的代码引用入口。
/// </summary>
/// <remarks>
/// XAML 编译器要求使用类型的程序集对定义类型的程序集有代码引用，否则找不到该程序集。
/// 使用本包 XAML 命名空间的应用须在页面构造时、InitializeComponent 之前调用 <see cref="Init"/>。
/// </remarks>
public static class MauiXaml
{
    /// <summary>
    /// 建立对本程序集的代码引用，并让 XAML 使用的控件类型对裁剪器静态可达。
    /// </summary>
    public static void Init()
    {
        _ = typeof(VideoView);
    }
}
