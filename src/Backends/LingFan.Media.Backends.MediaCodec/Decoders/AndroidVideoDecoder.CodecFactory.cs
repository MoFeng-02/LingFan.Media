using System.Runtime.InteropServices;
using Android.Graphics;
using Android.Media;
using Android.Views;
using Java.Nio;
using LingFan.Media.GPUShare.Android; // AndroidHardwareBufferFrameResource（跨 GPU API 中立帧 DTO，消费方向：Backends->GPUShare.Android）
using LingFan.Media.GPUShare.Android.Bridge; // AndroidAhbRgbaBridge（解码侧 GLES/EGL->AHB 桥接，GPUShare.Android android 资产）
using AndroidMediaCodec = Android.Media.MediaCodec;
using PixelFormat = LingFan.Media.Abstractions.PixelFormat;

namespace LingFan.Media.Backends.MediaCodec.Decoders;

// AndroidVideoDecoder 的 编码器创建段（CreateVideoCodec/TryCreatePreferredHardwareCodec/软件候选列表），部分类，由 AndroidVideoDecoder.CodecSetup.cs 按职责拆分，编译期等价。
internal sealed unsafe partial class AndroidVideoDecoder
{
    /// <summary>创建视频解码器。默认按 MIME 取系统首选（通常为硬件解码器，实时性最佳）；
    /// <paramref name="preferSoftwareDecoder"/> 为真时走 AOSP 软件解码器阶梯
    /// （<see cref="SoftwareCodecCandidates"/>，c2 新栈优先、OMX.google 旧栈兜底）-> 按类型任选。</summary>
    /// <remarks>ByteBuffer 输出对硬件解码器同样安全：灵活 YUV420 由平台契约保证全解码器支持，
    /// 且等价于灵活格式的厂商私有格式仍可经 getOutputImage 取到标准化平面。</remarks>
    private AndroidMediaCodec CreateVideoCodec(string mime, VideoCodec codec, bool preferSoftwareDecoder)
    {
        // 开关状态必须可见：环境变量注入（adb shell setprop debug.mono.env）可能因构建配置失效，
        // 若不打印就无法区分「开关没生效」与「软解也坏帧」——两者结论完全相反。
        _logger.LogInformation(
            "[ANDROID-VID] 解码策略: 强制软解={Sw} 优先Codec2={C2} 桥接零拷贝={Zc}（本次请求={ReqSoft}）",
            AndroidVideoDecodePolicy.ForceSoftwareDecoder,
            AndroidVideoDecodePolicy.PreferCodec2HardwareDecoder,
            AndroidVideoDecodePolicy.EnableHardwareZeroCopy,
            preferSoftwareDecoder);

        if (preferSoftwareDecoder)
        {
            // 软解候选顺序按输出模式区分（两类组件在两种模式下的失效模式相反）：
            // · Surface 输出（AHB 零拷贝桥接）：c2.android 优先。OMX.google 旧组件在
            //   SurfaceTexture/GL 消费者模式下吞输入不吐输出（产帧数次后永久停摆，
            //   画面冻结在首帧附近、音频正常播完）。
            // · ByteBuffer 输出（CPU 路径）：OMX.google 优先。c2 软解 + ByteBuffer 命中
            //   numClientBuffers 僵死（解码器不归还输出缓冲）。
            var candidates = _useAhbFrames
                ? SoftwareCodecCandidatesSurfaceFirst(codec)
                : SoftwareCodecCandidates(codec);
            foreach (string name in candidates)
            {
                try
                {
                    var sw = AndroidMediaCodec.CreateByCodecName(name);
                    _codecName = name;
                    _hardwareDecoder = false;
                    return sw;
                }
                catch (Exception ex) when (ex is Java.Lang.IllegalArgumentException or Java.Lang.IllegalStateException)
                {
                    // 该软解在本机不存在（旧/裁剪机型）：试下一个，最后按类型任选。
                }
            }
        }

        // 优先挑 Codec2 栈的厂商硬解（如 c2.qti.avc.decoder），而不是系统按类型默认给出的
        // 旧 OMX 实现（OMX.qcom.video.decoder.avc）。后者在 ByteBuffer + 灵活 YUV 输出下存在开播期
        // 输出坏帧现象（宏块 garbage、参考帧损坏），且不报任何错误。Codec2 实现是同一硬件的
        // 另一套框架封装，可作为低风险对照。任何一步失败都回落到原来的 CreateDecoderByType。
        var hw = TryCreatePreferredHardwareCodec(mime);
        if (hw is not null)
            return hw;

        var obj = AndroidMediaCodec.CreateDecoderByType(mime);
        _codecName = obj.Name ?? "unknown";
        // 名称约定判定软/硬（CodecInfo.IsSoftwareOnly 为 API 29+；名称前缀是全版本可用的稳定判据）。
        _hardwareDecoder = !(_codecName.StartsWith("c2.android.", StringComparison.Ordinal)
            || _codecName.StartsWith("OMX.google.", StringComparison.Ordinal));
        return obj;
    }

    /// <summary>
    /// 枚举本机支持该 mime 的解码器，按「Codec2 厂商硬解 -> OMX 厂商硬解」顺序创建（跳过软件实现）。
    /// 同时打印全部候选名，便于在设备上对照。失败返回 <c>null</c>，调用方回落到按类型创建。
    /// </summary>
    private AndroidMediaCodec? TryCreatePreferredHardwareCodec(string mime)
    {
        if (!AndroidVideoDecodePolicy.PreferCodec2HardwareDecoder)
            return null;
        if (!OperatingSystem.IsAndroidVersionAtLeast(26))
            return null; // MediaCodecList(MediaCodecListKind) 为 API 26+

        List<string> c2 = new(), omx = new();
        try
        {
            var list = new Android.Media.MediaCodecList(Android.Media.MediaCodecListKind.AllCodecs);
            var infos = list.GetCodecInfos();
            if (infos is null)
                return null;
            foreach (var info in infos)
            {
                if (info is null || info.IsEncoder)
                    continue;
                string? name = info.Name;
                if (string.IsNullOrEmpty(name))
                    continue;
                if (!info.GetSupportedTypes().Contains(mime))
                    continue;
                // 软解实现（AOSP 自带）不作为硬解候选。
                if (name.StartsWith("c2.android.", StringComparison.Ordinal)
                    || name.StartsWith("OMX.google.", StringComparison.Ordinal))
                    continue;
                if (name.StartsWith("c2.", StringComparison.Ordinal))
                    c2.Add(name);
                else if (name.StartsWith("OMX.", StringComparison.Ordinal))
                    omx.Add(name);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[ANDROID-VID] 解码器清单枚举失败，回落按类型创建。");
            return null;
        }

        _logger.LogInformation("[ANDROID-VID] 解码器候选: c2硬解=[{C2}] omx硬解=[{Omx}]",
            c2.Count == 0 ? "无" : string.Join(",", c2),
            omx.Count == 0 ? "无" : string.Join(",", omx));

        foreach (string name in c2.Concat(omx))
        {
            try
            {
                var c = AndroidMediaCodec.CreateByCodecName(name);
                _codecName = name;
                _hardwareDecoder = true;
                return c;
            }
            catch (Exception ex) when (ex is Java.Lang.IllegalArgumentException
                                          or Java.Lang.IllegalStateException
                                          or Java.IO.IOException)
            {
                _logger.LogWarning("[ANDROID-VID] 解码器 {Name} 创建失败，试下一个：{Msg}", name, ex.Message);
            }
        }
        return null;
    }

    /// <summary>AOSP 软件解码器候选。
    /// <b>OMX.google 排在 c2.android 之前</b>：c2 软解 + ByteBuffer 会命中
    /// numClientBuffers 僵死（解码器不再归还输出缓冲），而 OMX.google 软解 + ByteBuffer 正常。
    /// 两者输出都是标准灵活 YUV 到 ByteBuffer，语义等价。</summary>
    private static string[] SoftwareCodecCandidates(VideoCodec codec) => codec switch
    {
        VideoCodec.H264 => new[] { "OMX.google.h264.decoder", "c2.android.avc.decoder" },
        VideoCodec.H265 => new[] { "OMX.google.hevc.decoder", "c2.android.hevc.decoder" },
        VideoCodec.AV1 => new[] { "c2.android.av1.decoder" },
        VideoCodec.VP9 => new[] { "c2.android.vp9.decoder", "OMX.google.vp9.decoder" },
        VideoCodec.MPEG2 => new[] { "c2.android.mpeg2.decoder", "OMX.google.mpeg2.decoder" },
        _ => new[] { "OMX.google.h264.decoder", "c2.android.avc.decoder" }
    };

    /// <summary>Surface 输出（AHB 零拷贝桥接）的 AOSP 软件解码器候选：<b>c2 新栈优先</b>。
    /// OMX.google 旧组件在 SurfaceTexture/GL 消费者模式下会吞输入不吐输出（产帧数次后永久停摆）；
    /// c2.android 是 ExoPlayer 等主流播放器 Surface 模式的标准软解路径。</summary>
    private static string[] SoftwareCodecCandidatesSurfaceFirst(VideoCodec codec) => codec switch
    {
        VideoCodec.H264 => new[] { "c2.android.avc.decoder", "OMX.google.h264.decoder" },
        VideoCodec.H265 => new[] { "c2.android.hevc.decoder", "OMX.google.hevc.decoder" },
        VideoCodec.AV1 => new[] { "c2.android.av1.decoder" },
        VideoCodec.VP9 => new[] { "c2.android.vp9.decoder", "OMX.google.vp9.decoder" },
        VideoCodec.MPEG2 => new[] { "c2.android.mpeg2.decoder", "OMX.google.mpeg2.decoder" },
        _ => new[] { "c2.android.avc.decoder", "OMX.google.h264.decoder" }
    };
}
