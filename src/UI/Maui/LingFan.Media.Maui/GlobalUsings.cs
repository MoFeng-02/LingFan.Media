// LingFan.Media.Maui 全局 using。
// Abstractions 契约（IMediaPlayer / VideoFrame / IVideoRenderer / IRenderTarget 等）在本层高频出现，
// 与 Avalonia 层保持同一写法：全局引入 + 消除 IRenderTarget 歧义。
global using LingFan.Media.Abstractions;
global using Microsoft.Extensions.Logging;

// 组合共享叶子（MediaBuilder / MediaOptions）
global using LingFan.Media.Composition;
