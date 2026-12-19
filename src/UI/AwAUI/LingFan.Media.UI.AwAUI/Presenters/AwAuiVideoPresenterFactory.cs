namespace LingFan.Media.UI.AwAUI;

/// <summary>
/// 创建跨平台 CPU 视频渲染器 <see cref="AwAuiVideoPresenter"/> 的工厂。
/// </summary>
/// <remarks>
/// 用于没有 D3D11 共享纹理互操作的平台；帧以 NV12 软件帧经 CPU 转为 AwAUI 位图后发布。
/// 每次 <see cref="Create"/> 返回独立实例。
/// </remarks>
public sealed class AwAuiVideoPresenterFactory : IVideoRendererFactory
{
    /// <inheritdoc/>
    public IVideoRenderer Create() => new AwAuiVideoPresenter();
}
