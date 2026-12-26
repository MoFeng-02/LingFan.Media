using LingFan.Media.Abstractions;

namespace LingFan.Media.Playback;

/// <summary>
/// 后端组配对：把 DI 集合注册的 demuxer / video / audio / subtitle 工厂按「后端名」聚合成组。
/// </summary>
/// <remarks>
/// <para><b>为什么按名而不按索引</b>：各集合的注册项数可以不同——解封装器可与解码后端
/// 独立注册（如纯托管 MP4 demux 只注册 demuxer），按索引对齐会把不相关的工厂错配成组，
/// 且组数被最短集合截断时多余后端被静默丢弃。</para>
/// <para><b>分组规则</b>：以 demuxer 集合的注册顺序为主序（回退顺位）；video/audio/subtitle
/// 按后端名匹配（同名多注册取首个）；demuxer 无同名解码器时与首个视频/音频解码后端组合
/// （容器层与解码层正交：解封装只产压缩 packet，任何解码器都可消费）。</para>
/// <para><b>独立解码后端</b>：只注册解码工厂、不注册解封装器的后端，
/// 追加为独立候选组（复用首个解封装器），同样按注册顺序参与回退——否则其失败会经
/// 「首个解码后端」兜底拖垮所有解封装组。</para>
/// <para>纯内存操作，无 I/O；不触碰任何工厂的原生初始化（只读类型名）。</para>
/// </remarks>
internal static class BackendGrouping
{
    /// <summary>按后端名聚合工厂组，保持 demuxer 注册顺序为回退顺位；独立解码后端追加为候选组。</summary>
    /// <param name="demuxers">解封装工厂集合（DI 注册序）。</param>
    /// <param name="videos">视频解码工厂集合。</param>
    /// <param name="audios">音频解码工厂集合。</param>
    /// <param name="subs">字幕解码工厂集合（可为空）。</param>
    /// <returns>后端组列表（解封装组 + 独立解码后端组，均保持注册序）。</returns>
    public static IReadOnlyList<BackendDescriptor> Group(
        IMediaDemuxerFactory[] demuxers, IVideoDecoderFactory[] videos,
        IAudioDecoderFactory[] audios, ISubtitleDecoderFactory[] subs)
    {
        var videoByName = IndexByName(videos);
        var audioByName = IndexByName(audios);
        var subByName = IndexByName(subs);

        var list = new List<BackendDescriptor>(demuxers.Length + videos.Length);
        var demuxerNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var demuxer in demuxers)
        {
            string name = NameOf(demuxer);
            demuxerNames.Add(name);
            // 同名优先（整套后端）；无同名解码器时取首个注册解码后端（容器层与解码层正交组合）
            var video = videoByName.GetValueOrDefault(name) ?? videos.FirstOrDefault();
            var audio = audioByName.GetValueOrDefault(name) ?? audios.FirstOrDefault();
            if (video == null && audio == null) continue; // 两路解码后端都缺席：该组不可用
            // 单路组合法：纯视频装配（无声画面/帧处理）或纯音频装配（音乐/录音播放）。
            list.Add(new BackendDescriptor(name, demuxer, video, audio, subByName.GetValueOrDefault(name)));
        }

        // 独立解码后端：无同名解封装器且未作为任何解封装组的兜底解码器时，
        // 复用首个解封装器追加为候选组（容器层与解码层正交），保持其注册顺序参与回退。
        // 视频侧与音频侧对称处理：只注册音频解码工厂的后端同样追加为独立候选组。
        if (demuxers.Length > 0)
        {
            foreach (var video in videos)
            {
                string name = NameOf(video);
                if (demuxerNames.Contains(name) || ReferenceEquals(video, videos.FirstOrDefault())) continue;
                var audio = audioByName.GetValueOrDefault(name) ?? audios.FirstOrDefault();
                list.Add(new BackendDescriptor(name, demuxers[0], video, audio, subByName.GetValueOrDefault(name)));
            }
            foreach (var audio in audios)
            {
                string name = NameOf(audio);
                if (demuxerNames.Contains(name) || ReferenceEquals(audio, audios.FirstOrDefault())) continue;
                // 同名独立视频组已产出（携带该音频工厂），不重复产组。
                if (list.Any(d => string.Equals(d.Name, name, StringComparison.Ordinal) && ReferenceEquals(d.AudioDecoder, audio))) continue;
                var video = videoByName.GetValueOrDefault(name) ?? videos.FirstOrDefault();
                list.Add(new BackendDescriptor(name, demuxers[0], video, audio, subByName.GetValueOrDefault(name)));
            }
        }
        return list;
    }

    /// <summary>按后端名查找其在回退顺位中的索引；名字为空或未命中返回 -1。</summary>
    /// <param name="backends">已聚合的后端组列表（顺序即回退顺位）。</param>
    /// <param name="name">后端名（如 <c>MediaOptions.PreferredBackend</c>）。</param>
    /// <remarks>
    /// <para>匹配为大小写不敏感：<paramref name="name"/> 来自宿主配置字符串，而 <see cref="Group"/> 的分组名取自运行时类型名。</para>
    /// <para>未命中返回 -1 而非抛异常：调用方据此区分「未配置」与「配置了不存在的后端」，两种情形均按无偏好继续回退。</para>
    /// </remarks>
    internal static int IndexOfName(IReadOnlyList<BackendDescriptor> backends, string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return -1;
        for (int i = 0; i < backends.Count; i++)
        {
            if (string.Equals(backends[i].Name, name, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    /// <summary>按后端名建索引（同名多注册取首个，保持注册序语义）。</summary>
    private static Dictionary<string, T> IndexByName<T>(T[] factories) where T : class
    {
        var map = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (var f in factories) map.TryAdd(NameOf(f), f);
        return map;
    }

    /// <summary>从工厂运行时类型名推导友好后端名（去除 Factory / DemuxerFactory / DecoderFactory / SubtitleDecoderFactory 后缀）。</summary>
    /// <remarks>关键：subtitle 工厂名含 SubtitleDecoderFactory，须最先剥离，否则与同后端 demuxer 名不一致（导致 subtitle 错配）。</remarks>
    internal static string NameOf(object factory)
    {
        var name = factory.GetType().Name;
        name = StripFactorySuffix(name);
        if (name.EndsWith("Video", StringComparison.Ordinal)
            || name.EndsWith("Audio", StringComparison.Ordinal))
        {
            name = name.Substring(0, name.Length - 5);
        }

        // 短实现名与公开后端名使用同一个归一化结果，配置名称和配对规则才能保持一致。
        return name switch
        {
            "MF" => "MediaFoundation",
            "VLC" => "VLCNative",
            _ => name,
        };
    }

    private static string StripFactorySuffix(string name)
    {
        const string subSuffix = "SubtitleDecoderFactory";
        if (name.EndsWith(subSuffix, StringComparison.Ordinal))
            return name.Substring(0, name.Length - subSuffix.Length);
        const string demuxerSuffix = "DemuxerFactory";
        if (name.EndsWith(demuxerSuffix, StringComparison.Ordinal))
            return name.Substring(0, name.Length - demuxerSuffix.Length);
        const string decoderSuffix = "DecoderFactory";
        if (name.EndsWith(decoderSuffix, StringComparison.Ordinal))
            return name.Substring(0, name.Length - decoderSuffix.Length);
        const string factorySuffix = "Factory";
        return name.EndsWith(factorySuffix, StringComparison.Ordinal)
            ? name.Substring(0, name.Length - factorySuffix.Length)
            : name;
    }
}