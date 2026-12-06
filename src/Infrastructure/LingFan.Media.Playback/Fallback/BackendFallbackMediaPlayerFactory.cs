using System.Collections.Concurrent;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Playback;

/// <summary>格式级记忆键：(容器格式, 主视频编码)。用于跨文件复用回退结果，避免每次同格式重走回退。</summary>
/// <remarks>不含任何后端硬编码，全部由运行时回退结果填充——对所有后端与 (容器,编解码) 组合一视同仁。</remarks>
internal readonly record struct FormatKey(ContainerFormat Container, VideoCodec Video);

/// <summary>
/// 后端回退调度器 / 中间件（契约纯净：仅依赖 Abstractions + DI.Abstractions，不引用任何具体后端）。
/// 同时实现 <see cref="IMediaPlayerFactory"/>（对外公开的播放器工厂）与 <see cref="IBackendRegistry"/>（只读后端检视）。
/// </summary>
/// <remarks>
/// <para><b>运行时单次判断回退</b>：<see cref="FallbackMediaPlayer.OpenAsync"/> 按 <see cref="Backends"/> 的 DI 注册顺序尝试每个后端组，
/// 命中即把 source 标识 -> 后端索引写入 <see cref="Cache"/>（后续直接命中）；全部失败抛 <see cref="MediaBackendUnsupportedException"/>。</para>
/// <para><b>每个播放独立</b>：本工厂为 Singleton，仅持有「后端选择缓存」（接口查找层），绝不共享任何 player 实例。</para>
/// <para><b>lookup 与 instance 不混淆</b>：<see cref="Backends"/> 持有的是 factory 接口（Singleton 无状态服务），不是 player/后端实例；
/// 命中后把这组 factory 接口交给核心 composer 的 <see cref="IMediaPlayerFactory.Create(IMediaDemuxerFactory, IVideoDecoderFactory, IAudioDecoderFactory, ISubtitleDecoderFactory?)"/> 去创建 Session。</para>
/// </remarks>
public sealed class BackendFallbackMediaPlayerFactory : IMediaPlayerFactory, IBackendRegistry
{
    private readonly IServiceProvider _sp;
    private readonly ILogger? _logger;
    private readonly IMediaPlayerFactory _composer;
    private readonly string? _preferredBackend;
    internal readonly IMediaStreamFactory? _streamFactory;
    internal readonly IFormatDetector? _formatDetector;
    private IReadOnlyList<BackendDescriptor>? _backends;
    private int _preferredWarned;

    /// <summary>source 标识 -> 命中后端索引（单次标记，后续直接命中）。跨所有 FallbackMediaPlayer 实例共享。</summary>
    internal readonly ConcurrentDictionary<string, int> Cache = new();

    /// <summary>格式级记忆：(容器, 视频编码) -> 命中后端索引。跨所有播放共享，避免同格式重复回退开销。</summary>
    /// <remarks>key 由运行时回退结果填充，无硬编码规则；mp4/H264 与 mp4/H265 各自独立记忆，互不污染。</remarks>
    internal readonly ConcurrentDictionary<FormatKey, int> FormatCache = new();

    /// <summary>
    /// 初始化 <see cref="BackendFallbackMediaPlayerFactory"/> 的新实例。
    /// </summary>
    /// <param name="sp">服务提供者；用于解析 keyed "composer" 核心工厂与各后端工厂组。</param>
    /// <param name="loggerFactory">可选日志工厂。</param>
    /// <param name="streamFactory">可选媒体流工厂；与 <paramref name="formatDetector"/> 同时提供时，
    /// 文件源在打开前做格式探测以命中格式级记忆（见 <see cref="FallbackMediaPlayer"/>）。</param>
    /// <param name="formatDetector">可选格式探测器。</param>
    /// <param name="preferredBackend">可选首选后端名；与已注册后端同名（大小写不敏感）时该组优先于格式记忆与源记忆。</param>
    /// <exception cref="InvalidOperationException">核心 composer 未注册（DI 中缺少 keyed "composer" 的 <see cref="IMediaPlayerFactory"/>）。</exception>
    public BackendFallbackMediaPlayerFactory(
        IServiceProvider sp,
        ILoggerFactory? loggerFactory = null,
        IMediaStreamFactory? streamFactory = null,
        IFormatDetector? formatDetector = null,
        string? preferredBackend = null)
    {
        _sp = sp;
        _logger = loggerFactory?.CreateLogger<BackendFallbackMediaPlayerFactory>();
        _streamFactory = streamFactory;
        _formatDetector = formatDetector;
        _preferredBackend = preferredBackend;
        _composer = sp.GetKeyedService<IMediaPlayerFactory>("composer")
                    ?? throw new InvalidOperationException(
                        "未找到 keyed \"composer\" 的 IMediaPlayerFactory（AddLingFanMedia 未注册核心 composer）。");
    }

    /// <inheritdoc />
    /// <remarks>返回一个尚未打开的 <see cref="FallbackMediaPlayer"/>；后端选择推迟到 <see cref="FallbackMediaPlayer.OpenAsync"/>。</remarks>
    public IMediaPlayer Create()
        => new FallbackMediaPlayer(this, _logger);

    /// <inheritdoc />
    /// <remarks>显式指定后端组：直接委托核心 composer 建 Session（无回退，供高级手动组合）。</remarks>
    public IMediaPlayer Create(
        IMediaDemuxerFactory demuxerFactory,
        IVideoDecoderFactory? videoDecoderFactory,
        IAudioDecoderFactory? audioDecoderFactory,
        ISubtitleDecoderFactory? subtitleDecoderFactory = null)
        => _composer.Create(demuxerFactory, videoDecoderFactory, audioDecoderFactory, subtitleDecoderFactory);

    /// <inheritdoc />
    /// <remarks>懒构建：首次访问时按「后端名」聚合后端组（见 <see cref="BackendGrouping"/>）——
    /// demuxer 注册顺序即回退顺位；解封装器可独立注册（无同名解码器时与首个解码后端正交组合），
    /// 独立解码后端（无同名解封装器）追加为候选组，各集合项数不同时也不会被截断或错配。</remarks>
    public IReadOnlyList<BackendDescriptor> Backends
    {
        get
        {
            if (_backends is null)
            {
                _backends = BackendGrouping.Group(
                    _sp.GetServices<IMediaDemuxerFactory>().ToArray(),
                    _sp.GetServices<IVideoDecoderFactory>().ToArray(),
                    _sp.GetServices<IAudioDecoderFactory>().ToArray(),
                    _sp.GetServices<ISubtitleDecoderFactory>().ToArray());
            }
            return _backends;
        }
    }

    /// <summary>首选后端在回退顺位中的索引；未配置或未命中为 -1。</summary>
    /// <remarks>
    /// <para>未命中只告警一次：名称拼错或该后端未注册时，每次打开都刷一条日志没有价值，
    /// 也不应阻断回退——按无偏好处理，仍能正常播放。</para>
    /// </remarks>
    internal int PreferredIndex
    {
        get
        {
            if (_preferredBackend is null) return -1;
            var index = BackendGrouping.IndexOfName(Backends, _preferredBackend);
            if (index < 0 && Interlocked.Exchange(ref _preferredWarned, 1) == 0)
            {
                _logger?.LogWarning(
                    "[Playback] 首选后端 {PreferredBackend} 未注册，已忽略该偏好并按常规顺序回退。已注册后端：{Backends}",
                    _preferredBackend,
                    string.Join(", ", Backends.Select(b => b.Name)));
            }
            return index;
        }
    }
}
