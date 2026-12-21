using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LingFan.Media.UI.Avalonia;
using LingFan.Media.AvaloniaTools.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using System;

namespace LingFan.Media.AvaloniaTools.Views;

/// <summary>主视图：播放器控件与打开/播放控制（移动端单视图形态亦复用）。</summary>
public partial class MainView : UserControl
{
    /// <summary>加载 XAML 组件。</summary>
    public MainView()
    {
        InitializeComponent();

        // VideoView 在 Attach 到视觉树时按已注册的 IVideoRendererFactory 集合解析渲染器，
        // 并自动回退（与后端回退同构）：GPU 原生渲染器在 Avalonia 控件内因需 Pointer/HWND 而失败，
        // 自动落到内置 SkiaVideoRenderer 软渲染（解码仍走 GPU）。须先注入 Services 供工厂解析。
        if (this.FindControl<VideoView>("VideoView") is { } videoView)
        {
            videoView.Services = App.Services;
        }
    }

    /// <summary>
    /// 打开文件按钮：经 TopLevel.StorageProvider 调起跨平台文件选择器（Windows 原生 / Android 系统选择器）。
    /// 选中后将路径交给 ViewModel 的 OpenFileCommand 完成打开与播放。
    /// </summary>
    /// <remarks>
    /// UI 事件回调是 void 签名（框架约束），不可改为 async Task；异步主体拆到
    /// <see cref="OnOpenClickAsync"/>，本壳同步调用并兜底全部异常——
    /// 避免 async void 异常逃逸导致进程崩溃（仓内 async void 禁令的边界豁免形态）。
    /// </remarks>
    private void OnOpenClick(object? sender, RoutedEventArgs e)
    {
        _ = OnOpenClickAsync();
    }

    private async Task OnOpenClickAsync()
    {
        try
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel is null)
                return;

            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择媒体文件",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("视频文件")
                    {
                        Patterns = new[] { "*.mp4", "*.mkv", "*.webm", "*.mov", "*.avi" }
                    },
                    new FilePickerFileType("所有文件") { Patterns = new[] { "*" } },
                }
            });

            if (files.Count > 0 && DataContext is MainViewModel vm)
            {
                // LocalPath 在桌面平台即文件系统路径；移动平台为 content URI，后续按需改为流方式打开。
                vm.OpenFileCommand.Execute(files[0].Path.LocalPath);
            }
        }
        catch (Exception ex)
        {
            if (DataContext is MainViewModel vm)
                vm.Status = $"打开文件失败：{ex.Message}";
        }
    }

    /// <summary>
    /// 打开内置样例按钮：经 DI 解析 <see cref="IBundledSampleProvider"/> 取打包样例的本地路径，
    /// 再交给 ViewModel 打开。无样例（Assets 未放 sample.mp4）时给出可读提示，不崩溃。
    /// </summary>
    private void OnOpenSampleClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
            return;

        var provider = App.Services?.GetService<IBundledSampleProvider>();
        var path = provider?.GetSamplePath();
        if (string.IsNullOrEmpty(path))
        {
            vm.Status = "未找到内置样例：请将 sample.mp4 放入共享工程 LingFan.Media.AvaloniaTools 的 Assets/ 目录后重新生成。";
            return;
        }

        vm.OpenFileCommand.Execute(path);
    }
}
