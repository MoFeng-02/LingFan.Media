using LingFan.Media.Backends.OpenHarmony.Decoders;
using LingFan.Media.Backends.OpenHarmony.Demuxer;

namespace LingFan.Media.Backends.OpenHarmony;

/// <summary>
/// OpenHarmony 后端（AVSource/AVDemuxer 解封装 + AVCodec 音视频解码）DI 注册扩展方法。
/// </summary>
/// <remarks>
/// <para>使用模式：<code>services.AddLingFanMedia().AddOpenHarmony(options =&gt; { ... })</code></para>
/// <para>注册的是工厂（Singleton），不是实例！Demuxer/Decoder 是 Session 级对象，由工厂 Create() 每次新建。</para>
/// <para><b>仅 OpenHarmony 可用</b>：构造与注册不做平台检查（允许 DI 注册），
/// 实际平台检查在 demuxer.OpenAsync / decoder.Initialize 内执行（<see cref="OpenHarmonyRuntime"/>）。
/// OHOS 必须显式注册本后端：NativeAOT 产物 RID 是 linux-musl-*，OS 自动探测无法识别 OHOS。</para>
/// <para>此方法为同步配置（config 分类），无 I/O。</para>
/// <para>依赖倒置：本后端只依赖 Abstractions 契约（IMediaDemuxerFactory / IVideoDecoderFactory /
/// IAudioDecoderFactory），绝不引用任何 Renderers 程序集。</para>
/// </remarks>
public static class OpenHarmonyExtensions
{
    /// <summary>
    /// 注册 OpenHarmony 后端（Demuxer + VideoDecoder + AudioDecoder）。
    /// </summary>
    /// <param name="builder">媒体构建器。</param>
    /// <param name="configure">OpenHarmony 后端配置回调（可选）。</param>
    /// <returns>构建器（链式调用）。</returns>
    public static MediaBuilder AddOpenHarmony(
        this MediaBuilder builder,
        Action<OpenHarmonyOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var options = new OpenHarmonyOptions();
        configure?.Invoke(options);

        // 注册后端入口（Singleton，持有选项，无原生全局状态）
        builder.Services.AddSingleton<OpenHarmonyBackend>();
        builder.Services.AddSingleton(options);

        // 注册工厂（集合注册 TryAddEnumerable：支持多后端并存、按 DI 注册顺序参与运行时回退）
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IMediaDemuxerFactory, OpenHarmonyDemuxerFactory>());
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IVideoDecoderFactory, OpenHarmonyVideoDecoderFactory>());
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IAudioDecoderFactory, OpenHarmonyAudioDecoderFactory>());

        return builder;
    }
}