// Global using directives for LingFan.Media.UI.AwAUI
// AwAUI 基础类型（PixelSize 等）
global using AwAUI;
// AwAUI 图形与互操作类型（Bitmap / GpuSurface）
global using AwAUI.Graphics;
global using AwAUI.Graphics.Interop;
// 统一帧契约（VideoFrame / SoftwareFrameResource）
global using LingFan.Media.Abstractions;
// 帧像素格式别名：AwAUI.Graphics 也有同名 PixelFormat（位图格式），避免歧义
global using MediaPixelFormat = LingFan.Media.Abstractions.PixelFormat;
