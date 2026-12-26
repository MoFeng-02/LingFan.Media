using LingFan.Media.Abstractions;

namespace LingFan.Media.Playback.Tests.Fakes
{
    /// <summary>按真实后端命名模拟 FFmpeg 解封装工厂，验证后端名归一化。</summary>
    internal sealed class FFmpegDemuxerFactory : StubDemuxerFactory
    {
    }

    /// <summary>按真实后端命名模拟 MediaFoundation 解封装工厂。</summary>
    internal sealed class MFDemuxerFactory : StubDemuxerFactory
    {
    }

    /// <summary>测试用媒体源：只带类型与标识符，不触达任何 I/O。</summary>
    internal sealed class TestMediaSource : IMediaSource
    {
        public TestMediaSource(string identifier, MediaSourceType type = MediaSourceType.File)
        {
            Identifier = identifier;
            Type = type;
        }

        public MediaSourceType Type { get; }

        public string Identifier { get; }
    }

    /// <summary>
    /// 分组测试用的解封装工厂。
    /// </summary>
    /// <remarks>
    /// 后端名由工厂的运行时类型名推导（剥离后缀），因此这里刻意用「名字 + DemuxerFactory」
    /// 的形式命名类型，让被测的分组规则可以直接按名配对。工厂方法一律抛异常：
    /// 分组只做接口配对，不应创建任何实例。
    /// </remarks>
    internal sealed class AlphaDemuxerFactory : StubDemuxerFactory
    {
    }

    /// <summary>分组测试用的第二个解封装工厂（后端名 Alpha 之外的一路）。</summary>
    internal sealed class BetaDemuxerFactory : StubDemuxerFactory
    {
    }

    /// <summary>分组测试用的第三个解封装工厂。</summary>
    internal sealed class GammaDemuxerFactory : StubDemuxerFactory
    {
    }

    /// <summary>分组测试用的字幕工厂；名字含 SubtitleDecoderFactory 后缀，用于验证后缀剥离顺序。</summary>
    internal sealed class AlphaSubtitleDecoderFactory : ISubtitleDecoderFactory
    {
        public ISubtitleDecoder Create(MediaTrack track) => throw new NotSupportedException("分组测试不创建实例");

        public Task<ISubtitleDecoder> CreateAsync(MediaTrack track, CancellationToken ct = default)
            => throw new NotSupportedException("分组测试不创建实例");
    }

    /// <summary>分组测试用的字幕工厂（后端名 Beta）。</summary>
    internal sealed class BetaSubtitleDecoderFactory : ISubtitleDecoderFactory
    {
        public ISubtitleDecoder Create(MediaTrack track) => throw new NotSupportedException("分组测试不创建实例");

        public Task<ISubtitleDecoder> CreateAsync(MediaTrack track, CancellationToken ct = default)
            => throw new NotSupportedException("分组测试不创建实例");
    }

    /// <summary>解封装工厂的公共抛异常实现，供各具体工厂类型继承。</summary>
    internal abstract class StubDemuxerFactory : IMediaDemuxerFactory
    {
        public IMediaDemuxer Create(IMediaStream stream) => throw new NotSupportedException("分组测试不创建实例");

        public Task<IMediaDemuxer> CreateAsync(IMediaStream stream, CancellationToken ct = default)
            => throw new NotSupportedException("分组测试不创建实例");
    }
}

namespace LingFan.Media.Playback.Tests.Fakes.Video
{
    /// <summary>按真实后端命名模拟 FFmpeg 视频解码工厂。</summary>
    internal sealed class FFmpegVideoDecoderFactory : IVideoDecoderFactory
    {
        public IVideoDecoder Create(VideoCodec codec, VideoSettings settings)
            => throw new NotSupportedException("分组测试不创建实例");

        public Task<IVideoDecoder> CreateAsync(VideoCodec codec, VideoSettings settings, CancellationToken ct = default)
            => throw new NotSupportedException("分组测试不创建实例");
    }

    /// <summary>按真实后端命名模拟 MediaFoundation 视频解码工厂。</summary>
    internal sealed class MFVideoDecoderFactory : IVideoDecoderFactory
    {
        public IVideoDecoder Create(VideoCodec codec, VideoSettings settings)
            => throw new NotSupportedException("分组测试不创建实例");

        public Task<IVideoDecoder> CreateAsync(VideoCodec codec, VideoSettings settings, CancellationToken ct = default)
            => throw new NotSupportedException("分组测试不创建实例");
    }

    /// <summary>
    /// 分组测试用的视频解码工厂（后端名 Alpha）。
    /// </summary>
    /// <remarks>
    /// 与音频侧同名类型分处两个命名空间：后端名只看运行时类型的简单名，
    /// 而视频与音频必须能推导出同一个后端名才会被配成一组。
    /// </remarks>
    internal sealed class AlphaDecoderFactory : IVideoDecoderFactory
    {
        public IVideoDecoder Create(VideoCodec codec, VideoSettings settings)
            => throw new NotSupportedException("分组测试不创建实例");

        public Task<IVideoDecoder> CreateAsync(VideoCodec codec, VideoSettings settings, CancellationToken ct = default)
            => throw new NotSupportedException("分组测试不创建实例");
    }

    /// <summary>分组测试用的视频解码工厂（后端名 Beta）。</summary>
    internal sealed class BetaDecoderFactory : IVideoDecoderFactory
    {
        public IVideoDecoder Create(VideoCodec codec, VideoSettings settings)
            => throw new NotSupportedException("分组测试不创建实例");

        public Task<IVideoDecoder> CreateAsync(VideoCodec codec, VideoSettings settings, CancellationToken ct = default)
            => throw new NotSupportedException("分组测试不创建实例");
    }

    /// <summary>分组测试用的独立视频解码工厂（无同名解封装器）。</summary>
    internal sealed class DeltaDecoderFactory : IVideoDecoderFactory
    {
        public IVideoDecoder Create(VideoCodec codec, VideoSettings settings)
            => throw new NotSupportedException("分组测试不创建实例");

        public Task<IVideoDecoder> CreateAsync(VideoCodec codec, VideoSettings settings, CancellationToken ct = default)
            => throw new NotSupportedException("分组测试不创建实例");
    }
}

namespace LingFan.Media.Playback.Tests.Fakes.Audio
{
    /// <summary>分组测试用的音频解码工厂（后端名 Alpha）。</summary>
    internal sealed class AlphaDecoderFactory : IAudioDecoderFactory
    {
        public IAudioDecoder Create(AudioCodec codec, AudioSettings settings)
            => throw new NotSupportedException("分组测试不创建实例");

        public Task<IAudioDecoder> CreateAsync(AudioCodec codec, AudioSettings settings, CancellationToken ct = default)
            => throw new NotSupportedException("分组测试不创建实例");
    }

    /// <summary>分组测试用的音频解码工厂（后端名 Beta）。</summary>
    internal sealed class BetaDecoderFactory : IAudioDecoderFactory
    {
        public IAudioDecoder Create(AudioCodec codec, AudioSettings settings)
            => throw new NotSupportedException("分组测试不创建实例");

        public Task<IAudioDecoder> CreateAsync(AudioCodec codec, AudioSettings settings, CancellationToken ct = default)
            => throw new NotSupportedException("分组测试不创建实例");
    }

    /// <summary>分组测试用的独立音频解码工厂（无同名解封装器）。</summary>
    internal sealed class EpsilonDecoderFactory : IAudioDecoderFactory
    {
        public IAudioDecoder Create(AudioCodec codec, AudioSettings settings)
            => throw new NotSupportedException("分组测试不创建实例");

        public Task<IAudioDecoder> CreateAsync(AudioCodec codec, AudioSettings settings, CancellationToken ct = default)
            => throw new NotSupportedException("分组测试不创建实例");
    }
}
