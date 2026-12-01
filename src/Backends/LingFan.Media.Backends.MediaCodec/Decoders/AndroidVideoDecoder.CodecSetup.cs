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

// AndroidVideoDecoder 的 CodecSetup 职责段（部分类，由 AndroidVideoDecoder.cs 按职责拆分，编译期等价）。
// 字段与核心编排（ctor/Initialize/DecodeAsync/FlushAsync/FeedInput/ReadOutput/DrainOutput/Dispose）在主文件；
// MediaCodec 双路径（Surface/AHB 零拷贝 + ByteBuffer I420）解码。
internal sealed partial class AndroidVideoDecoder
{
    /// <summary>以「灵活 YUV420 + 显式尺寸」配置 ByteBuffer 输出；被拒时降级到软件解码器重试一次。</summary>
    /// <remarks>显式 width/height 用容器声明值：硬件解码器普遍拒绝 csd-only 配置，而真实可见尺寸
    /// 由输出格式的 crop 矩形给出（见 <see cref="ReadOutputFormat"/>），故此处无需也不应依赖
    /// 手写 SPS 解析（该解析器已证伪，会把 1080x1920 解成 16x32）。</remarks>
    private void ConfigureFlexibleYuv(ref AndroidMediaCodec codecObj, string mime, VideoCodec codec,
        ReadOnlyMemory<byte> csd, int frameW, int frameH, Surface? outputSurface, bool useAhbFrames)
    {
        // csd 拆分诊断（在设备上核对 SPS/PPS 切分是否正确；拆不出 PPS 会回退单 csd-0 旧形态）。
        byte[] spsB = Array.Empty<byte>(), ppsB = Array.Empty<byte>();
        bool splitOk = mime == "video/avc" && TrySplitAvcCsd(csd, out spsB, out ppsB) && ppsB.Length > 0;
        _logger.LogInformation("[ANDROID-VID] csd 拆分: 成功={Ok} SPS={SpsLen}B PPS={PpsLen}B（总 {Total}B）",
            splitOk, splitOk ? spsB.Length : csd.Length, splitOk ? ppsB.Length : 0, csd.Length);

        try
        {
            codecObj.Configure(BuildFormat(mime, csd, frameW, frameH, useAhbFrames),
                useAhbFrames ? outputSurface : null, null, 0);
            return;
        }
        catch (Exception ex) when (ex is Java.Lang.IllegalArgumentException or Java.Lang.IllegalStateException)
        {
            _logger.LogWarning("[ANDROID-VID] 解码器 {Name} 配置被拒（{Reason}），降级软件解码器重试",
                _codecName, ex.Message);
        }

        // 硬件解码器拒绝该配置：换软件解码器（c2/OMX 阶梯）重试。软件路径不支持 AHB 零拷贝，
        // 释放桥接 Surface 并回退 ByteBuffer CPU 路径（useAhbFrames=false）。
        codecObj.Release();
        _bridge?.Dispose();
        _bridge = null;
        _outputSurface = null;
        _useAhbFrames = false;
        codecObj = CreateVideoCodec(mime, codec, preferSoftwareDecoder: true);
        codecObj.Configure(BuildFormat(mime, csd, frameW, frameH, false), null, null, 0);
    }

    /// <summary>构造解码器输入格式（每次 configure 需新实例：MediaFormat 被 configure 消费后不应复用）。
    /// 输出到 Surface（AHB 零拷贝路径）时颜色格式由 Surface 决定，不强制灵活 YUV420；回退 ByteBuffer 路径时才设。</summary>
    private static MediaFormat BuildFormat(string mime, ReadOnlyMemory<byte> csd, int frameW, int frameH, bool useAhbFrames)
    {
        var fmt = new MediaFormat();
        fmt.SetString(MediaFormat.KeyMime, mime);
        if (frameW > 0) fmt.SetInteger(MediaFormat.KeyWidth, frameW);
        if (frameH > 0) fmt.SetInteger(MediaFormat.KeyHeight, frameH);
        // 仅 ByteBuffer 回退路径强制灵活 YUV420（令 getOutputImage 返回标准化三平面，屏蔽厂商私有布局差异）；
        // Surface 输出路径（AHB 零拷贝）颜色格式由 Surface 决定，无需也不能设 KeyColorFormat。
        if (!useAhbFrames)
            fmt.SetInteger(MediaFormat.KeyColorFormat, (int)MediaCodecCapabilities.Formatyuv420flexible);
        // H.264/5 参数集必须按 NAL 类型拆分为 csd-0(SPS)/csd-1(PPS)（AOSP MediaCodec 契约）。
        // 全部塞进单个 csd-0 时 Surface 输出模式的解码器会吞输入不吐输出（画面冻结；
        // ByteBuffer 模式部分解码器自行重解析故未暴露）。解析失败时保守回退单 csd-0。
        if (csd.Length > 0)
        {
            if (mime == "video/avc" && TrySplitAvcCsd(csd, out var sps, out var pps) && pps.Length > 0)
            {
                fmt.SetByteBuffer("csd-0", ByteBuffer.Wrap(sps));
                fmt.SetByteBuffer("csd-1", ByteBuffer.Wrap(pps));
            }
            else
            {
                fmt.SetByteBuffer("csd-0", ByteBuffer.Wrap(csd.ToArray()));
            }
        }
        // 显式输入缓冲上限：解码器按 SPS 推出的 max-input-size 可能过小，大关键帧会被截断喂入 -> 码流损坏。
        fmt.SetInteger(MediaFormat.KeyMaxInputSize, 2 << 20);
        return fmt;
    }

    /// <summary>把 Annex-B 起始码格式的 AVC 参数集拆为 SPS（csd-0）与 PPS（csd-1）两部分。</summary>
    /// <remarks>按 0x000001/0x0000000001 起始码切出 NAL，SPS(nalType 7) 与前置 SEI(6) 归 csd-0，
    /// PPS(nalType 8) 归 csd-1；各段保留自身起始码（解码器需要）。无法切出 PPS 时返回 false。</remarks>
    private static bool TrySplitAvcCsd(ReadOnlyMemory<byte> csd, out byte[] sps, out byte[] pps)
    {
        sps = Array.Empty<byte>();
        pps = Array.Empty<byte>();
        var data = csd.Span;
        var spsRanges = new List<(int Start, int Length)>();
        var ppsRanges = new List<(int Start, int Length)>();
        int i = 0;
        while (i + 4 <= data.Length)
        {
            // 找起始码（3 或 4 字节）
            int sc;
            if (i + 3 <= data.Length && data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1) sc = 3;
            else if (i + 4 <= data.Length && data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 0 && data[i + 3] == 1) sc = 4;
            else { i++; continue; }

            int nalStart = i + sc;
            if (nalStart >= data.Length) break;
            byte nalType = (byte)(data[nalStart] & 0x1F);

            // 找下一个起始码（或结尾）
            int j = nalStart + 1;
            int nalEnd = data.Length;
            while (j + 3 <= data.Length)
            {
                if (data[j] == 0 && data[j + 1] == 0 && data[j + 2] == 1) { nalEnd = j; break; }
                if (j + 4 <= data.Length && data[j] == 0 && data[j + 1] == 0 && data[j + 2] == 0 && data[j + 3] == 1) { nalEnd = j; break; }
                j++;
            }

            if (nalType == 7) spsRanges.Add((i, nalEnd - i));
            else if (nalType == 8) ppsRanges.Add((i, nalEnd - i));

            i = nalEnd;
        }

        if (spsRanges.Count == 0 || ppsRanges.Count == 0)
            return false;

        sps = JoinRanges(data, spsRanges);
        pps = JoinRanges(data, ppsRanges);
        return true;
    }

    /// <summary>把 (偏移,长度) 列表对应的段拼接为一个数组（各段含起始码）。</summary>
    private static byte[] JoinRanges(ReadOnlySpan<byte> data, List<(int Start, int Length)> ranges)
    {
        int total = 0;
        foreach (var (_, len) in ranges) total += len;
        var result = new byte[total];
        int pos = 0;
        foreach (var (start, len) in ranges)
        {
            data.Slice(start, len).CopyTo(result.AsSpan(pos));
            pos += len;
        }
        return result;
    }

    /// <summary>尝试建立 GLES/EGL 桥接的 AHB 输出 Surface（GPU 零拷贝前置）：构造
    /// <see cref="AndroidAhbRgbaBridge"/> 并初始化 EGL/GLES 上下文、SurfaceTexture 与输出 Surface。
    /// 失败（API&lt;29 或 EGL/GLES 不可用）则回退 ByteBuffer CPU 路径，返回 false。</summary>
    /// <remarks>DIP：桥接仅依赖 Abstractions + GPUShare.Android，本解码器不引用任何 Renderer 或图形 API 绑定。
    /// 桥接初始化抛 <see cref="NotSupportedException"/> 视为「环境不支持」，catch 回退，不影响 ByteBuffer 主路径。</remarks>
    private bool TryCreateAhbOutputSurface(int frameW, int frameH)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            _logger.LogTrace("[ANDROID-AHB-DEC] API<29，GLES 桥接不可用，回退 ByteBuffer CPU 路径。");
            return false;
        }
        try
        {
            _bridge = new AndroidAhbRgbaBridge(frameW, frameH, _logger);
            _bridge.Initialize(); // 失败抛 NotSupportedException（EGL/GLES 配置缺失）
            _outputSurface = _bridge.OutputSurface;
            _logger.LogInformation(
                "[ANDROID-AHB-DEC] GLES/EGL 桥接 Surface 就绪（{W}x{H}），零拷贝路径启用。",
                _bridge.FrameWidth, _bridge.FrameHeight);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[ANDROID-AHB-DEC] GLES 桥接初始化失败，回退 ByteBuffer CPU 路径。");
            _bridge?.Dispose();
            _bridge = null;
            _outputSurface = null;
            return false;
        }
    }
}
