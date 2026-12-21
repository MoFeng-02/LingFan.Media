// LingFan.Media.UI.Maui 全局 using。
// Abstractions 契约（IMediaPlayer / VideoFrame / IVideoRenderer / IRenderTarget 等）在本层高频出现，
// 与 Avalonia 层保持同一写法：全局引入 + 消除 IRenderTarget 歧义。
global using LingFan.Media.Abstractions;
global using Microsoft.Extensions.Logging;

// 组合共享叶子（MediaBuilder / MediaOptions）
global using LingFan.Media.Composition;

// ==== 平台视图类型名的分叉点 ====
// VideoViewHandler 的 TPlatformView 必须是「编译期已知的具体类型」，而本工程多目标
// （net10.0-windows... / net10.0-android）。MAUI SingleProject 只按 TFM 裁剪
// Platforms/<平台>/ 目录，Handlers/ 下的文件在两个 TFM 都会编译，因此若在 handler 里
// 写死平台类型，另一个 TFM 会 CS0246（类型不存在）。
//
// 解法：用全局 using 别名把「平台视图」这个名字绑到当前 TFM 的实现上。
// 类型名解析的分叉集中在这一处（另一处是 MauiAppBuilderExtensions 的按平台注册），
// handler 与控件的业务代码完全平台无关：平台差异收敛到平台实现，共享代码零平台分支。
#if ANDROID
global using MauiVideoPlatformView = LingFan.Media.UI.Maui.Platforms.Android.MauiVideoPlatformView;
#elif IOS || MACCATALYST
global using MauiVideoPlatformView = LingFan.Media.UI.Maui.Platforms.Apple.MauiVideoPlatformView;
#else
global using MauiVideoPlatformView = LingFan.Media.UI.Maui.Platforms.Windows.MauiVideoPlatformView;
#endif
