using LingFan.Media.Abstractions;
using LingFan.Media.Apple.Shared;

namespace LingFan.Media.Backends.Apple.Demuxer;

/// <summary>
/// 资产打开分部：AVURLAsset 轨道枚举、轨道/元数据构建与 AVAssetReader passthrough 输出绑定。
/// </summary>
internal sealed partial class AppleDemuxer
{
    private void OpenCore(string location)
    {
        _asset = AppleAvFoundation.CreateUrlAsset(location, out string? assetDiag);
        if (_asset == nint.Zero)
            throw new InvalidOperationException(
                $"[APPLE-DEMUX] 无法创建 AVURLAsset: {location}（{assetDiag ?? "未知步骤"}）");

        Console.WriteLine("[APPLE-DIAG] step=asset-created");
        _tracksArray = AppleAvFoundation.GetTracks(_asset);
        Console.WriteLine($"[APPLE-DIAG] step=tracks handle=0x{_tracksArray:X}");
        if (_tracksArray == nint.Zero)
            throw new InvalidOperationException("[APPLE-DEMUX] 无法取得资产轨道数组");

        int count = AppleAvFoundation.GetArrayCount(_tracksArray);
        Console.WriteLine($"[APPLE-DIAG] step=track-count n={count}");
        var source = new List<SourceTrack>(count);
        var mediaTracks = new List<MediaTrack>(count);

        for (int i = 0; i < count; i++)
        {
            nint track = AppleAvFoundation.GetArrayObject(_tracksArray, i);
            if (track == nint.Zero) continue;
            nint retained = AppleRuntime.CFRetain(track);
            Console.WriteLine($"[APPLE-DIAG] step=track[{i}] handle=0x{retained:X}");

            string? mt = AppleAvFoundation.GetTrackMediaType(track);
            Console.WriteLine($"[APPLE-DIAG] step=track[{i}].mediaType={mt}");
            TrackType type;
            if (mt == "vide") type = TrackType.Video;
            else if (mt == "soun") type = TrackType.Audio;
            else if (mt == "sbtl") type = TrackType.Subtitle;
            else
            {
                // 非音视频/字幕轨道（如闭封面、元数据）跳过，不纳入解封装
                AppleRuntime.CFRelease(retained);
                continue;
            }

            var st = new SourceTrack { Index = i, Track = retained, Type = type };

            if (type == TrackType.Video)
            {
                uint sub = AppleAvFoundation.GetTrackCodecSubType(track);
                Console.WriteLine($"[APPLE-DIAG] step=track[{i}].subtype=0x{sub:X}");
                st.VideoCodec = AppleCodecMaps.FourCharToVideoCodec(sub);
                int w = AppleAvFoundation.GetTrackWidth(track);
                Console.WriteLine($"[APPLE-DIAG] step=track[{i}].width={w}");
                int h = AppleAvFoundation.GetTrackHeight(track);
                Console.WriteLine($"[APPLE-DIAG] step=track[{i}].height={h}");
                st.Extra = AppleAvFoundation.GetTrackExtraData(track);
                Console.WriteLine($"[APPLE-DIAG] step=track[{i}].extra={st.Extra.Length}bytes");
                var vinfo = new VideoTrackInfo
                {
                    Width = w,
                    Height = h,
                    FrameRate = 0,
                    PixelFormat = PixelFormat.YUV420P, // 占位；解码器初始化时由 VideoToolbox 输出格式定
                    Duration = TimeSpan.Zero,
                    CodecConfiguration = st.Extra,
                };
                mediaTracks.Add(new MediaTrack
                {
                    Index = i,
                    Type = TrackType.Video,
                    VideoCodec = st.VideoCodec,
                    VideoInfo = vinfo,
                    Language = null,
                });
            }
            else if (type == TrackType.Audio)
            {
                uint sub = AppleAvFoundation.GetTrackCodecSubType(track);
                st.AudioCodec = AppleCodecMaps.FourCharToAudioCodec(sub);
                // AAC 的 AudioSpecificConfig 经 magic cookie 官方入口取（视频参数集 API 不适用音频）
                st.Extra = AppleAvFoundation.GetAudioMagicCookie(track);
                AppleAvFoundation.GetAudioStreamFormat(track, out int sr, out int ch);
                Console.WriteLine($"[APPLE-DIAG] step=track[{i}].audio cookie={st.Extra.Length}bytes {sr}Hz/{ch}ch");
                var ainfo = new AudioTrackInfo
                {
                    SampleRate = sr,
                    Channels = ch,
                    BitsPerSample = 0,
                    CodecConfiguration = st.Extra,
                    Duration = TimeSpan.Zero,
                };
                mediaTracks.Add(new MediaTrack
                {
                    Index = i,
                    Type = TrackType.Audio,
                    AudioCodec = st.AudioCodec,
                    AudioInfo = ainfo,
                    Language = null,
                });
            }
            else
            {
                mediaTracks.Add(new MediaTrack { Index = i, Type = type });
            }

            source.Add(st);
        }

        _sourceTracks = source;
        _tracks = mediaTracks;

        // 元数据：时长 + 容器格式
        Console.WriteLine("[APPLE-DIAG] step=duration-begin");
        AppleRuntime.CMTime dur = AppleAvFoundation.GetAssetDuration(_asset);
        Console.WriteLine($"[APPLE-DIAG] step=duration value={dur.value}/{dur.timescale}");
        _metadata = new MediaMetadata
        {
            Duration = TimeSpan.FromSeconds(dur.ToSeconds()),
            ContainerFormat = AppleCodecMaps.ContainerFromLocation(location),
        };

        Console.WriteLine("[APPLE-DIAG] step=reader-begin");
        CreateReader(TimeSpan.Zero);
        Console.WriteLine("[APPLE-DIAG] step=reader-done");
    }

    /// <summary>创建 AVAssetReader 并为每个视频/音频轨绑定 passthrough 输出。start &gt; 0 时设定 timeRange 实现定位。</summary>
    private void CreateReader(TimeSpan start)
    {
        CloseReaderOnly();

        nint error = nint.Zero;
        _reader = AppleAvFoundation.CreateAssetReader(_asset, out error);
        if (_reader == nint.Zero)
        {
            throw new InvalidOperationException(
                $"[APPLE-DEMUX] AVAssetReader 创建失败（error={(long)error}）。");
        }

        if (start > TimeSpan.Zero)
        {
            AppleRuntime.CMTimeRangeMake(out var range, AppleRuntime.CMTime.FromTicks(start.Ticks), AppleRuntime.CMTimePositiveInfinity);
            AppleRuntime.objc_msgSend(_reader, AppleRuntime.Sel("setTimeRange:"), ref range);
        }

        _outputs = new List<AppleTrackOutput>();
        foreach (var st in _sourceTracks!)
        {
            if (st.Type != TrackType.Video && st.Type != TrackType.Audio) continue;
            nint output = AppleAvFoundation.CreateTrackOutput(st.Track, nint.Zero); // passthrough
            if (output == nint.Zero) continue;
            AppleAvFoundation.AssetReaderAddOutput(_reader, output);
            _outputs.Add(new AppleTrackOutput { Index = st.Index, Output = output, Eof = false });
        }

        if (!AppleAvFoundation.AssetReaderStartReading(_reader))
            throw new InvalidOperationException("[APPLE-DEMUX] AVAssetReader startReading 失败。");

        _nextOutput = 0;
    }
}