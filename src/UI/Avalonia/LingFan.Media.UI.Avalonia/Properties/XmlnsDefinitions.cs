using Avalonia.Metadata;

// XAML 命名空间映射：把本程序集的 CLR 命名空间映射到仓库 URL，
// 使用方只需声明 xmlns:media="https://github.com/MoFeng-02/LingFan.Media"，
// 无需再写 clr-namespace 与 assembly。
// URI 须与 Directory.Build.props 的 RepositoryUrl 保持一致（全仓唯一写法）。
// using: 与 clr-namespace: 两种写法继续可用，本特性是增量。
[assembly: XmlnsDefinition("https://github.com/MoFeng-02/LingFan.Media", "LingFan.Media.UI.Avalonia")]
