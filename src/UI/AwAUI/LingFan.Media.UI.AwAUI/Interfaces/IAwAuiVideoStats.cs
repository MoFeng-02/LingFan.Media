namespace LingFan.Media.UI.AwAUI;

/// <summary>
/// AwAUI 视频渲染器的运行计数（线程安全读取，用于状态展示与诊断）。
/// </summary>
/// <remarks>
/// 计数只增不减；每一帧从进入 <see cref="IVideoRenderer.Present"/> 起，在硬件导出、纹理导入、
/// 位图发布等阶段分别累计，便于区分「解码没出帧」「导出失败」与「上屏成功」。
/// </remarks>
public interface IAwAuiVideoStats
{
    /// <summary>收到的硬件解码帧数（<see cref="IGpuTextureResource"/> 硬件帧资源）。</summary>
    long HardwareFramesSeen { get; }

    /// <summary>收到的软件帧数（<see cref="SoftwareFrameResource"/>）。</summary>
    long SoftwareFramesSeen { get; }

    /// <summary>GPU 转换并成功导出共享表面/句柄，或成功固定 AHB 寿命引用的硬件帧数。</summary>
    long HardwareExported { get; }

    /// <summary>硬件纹理成功导入 AwAUI 并发布到 <see cref="IAwAuiVideoRenderer.Surface"/> 的帧数。</summary>
    long GpuImportedPresented { get; }

    /// <summary>以 CPU 位图发布到 <see cref="IAwAuiVideoRenderer.Surface"/> 的帧数（软件帧与回退帧合计）。</summary>
    long BitmapPresented { get; }

    /// <summary>GPU 帧改用 CPU 回读路径的帧数（支持回读的平台在互操作不可用或导出失败时增加）。</summary>
    long CpuReadbackFrames { get; }

    /// <summary>因帧资源类型或格式不受支持、或转换失败而未上屏的帧数。</summary>
    long SkippedFrames { get; }

    /// <summary>渲染器已解绑或释放后仍被投递而丢弃的帧数。</summary>
    long DroppedFrames { get; }

    /// <summary>AwAUI 导入外部纹理失败的次数。</summary>
    long ImportFailures { get; }

    /// <summary>帧转位图失败的次数（软件帧转换或硬解回读路径）。</summary>
    long BitmapDecodeFailures { get; }

    /// <summary>硬解帧 GPU 转换或共享句柄导出失败的次数。</summary>
    long HardwareExportFailures { get; }

    /// <summary>硬解待上屏槽中的旧帧被新帧覆盖而回收的次数。</summary>
    long PendingDroppedFrames { get; }

    /// <summary>AwAUI 报告 GPU 互操作上下文丢失的次数。</summary>
    long ContextLostCount { get; }
}
