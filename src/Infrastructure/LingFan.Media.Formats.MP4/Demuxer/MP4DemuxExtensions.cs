using LingFan.Media.Composition;
using LingFan.Media.Formats.MP4.Demuxer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LingFan.Media.Formats.MP4;

/// <summary>
/// 自研 MP4 解封装器 DI 注册扩展。
/// </summary>
/// <remarks>
/// <para>使用模式：<code>services.AddLingFanMedia().AddMP4Demux().AddFFmpeg()...</code></para>
/// <para>集合注册（TryAddEnumerable）：与其他解封装后端并存，<b>注册顺序即回退顺位</b>——
/// 注册在 FFmpeg 之前则 MP4 文件优先走自研路径，不支持形态显式拒绝后由回退中间件交 FFmpeg。</para>
/// <para>纯托管零原生：注册本扩展不加载任何原生库；只播视频且解码走 Vulkan Video 时
/// 全链无 FFmpeg 依赖。</para>
/// </remarks>
public static class MP4DemuxExtensions
{
    /// <summary>注册自研 MP4 解封装器工厂（Singleton，集合注册参与回退顺位）。</summary>
    /// <param name="builder">媒体构建器。</param>
    /// <returns>构建器（链式调用）。</returns>
    public static MediaBuilder AddMP4Demux(this MediaBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IMediaDemuxerFactory, MP4DemuxerFactory>());
        return builder;
    }
}