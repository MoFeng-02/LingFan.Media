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

// AndroidVideoDecoder 的 输出格式段（ReadOutputFormat），部分类，由 AndroidVideoDecoder.CodecSetup.cs 按职责拆分，编译期等价。
internal sealed unsafe partial class AndroidVideoDecoder
{
    private void ReadOutputFormat(MediaFormat fmt)
    {
        // 帧由 ExtractI420FromImage 按 plane 的 pixelStride/rowStride 统一产出标准紧凑 I420，
        // 与底层是 NV12/semiplanar 还是 I420/planar 无关（灵活 YUV420 二者皆可能）。

        // 可见区（crop 矩形）
        // 平台契约：输出格式的 width/height 是「视频帧」尺寸（常按 16 对齐做了填充），真正的可见图像
        // 只占其中一部分，由 crop 矩形界定，且右/下坐标是「减 1」语义：
        //   width  = crop-right  + 1 - crop-left
        //   height = crop-bottom + 1 - crop-top
        // 键不存在时视频占满整帧。常量 KEY_CROP_* 直到 API 33 才公开，但字符串键自 Lollipop 起即有效，
        // 故统一用字符串键读取以覆盖全版本。
        int fw = fmt.ContainsKey(MediaFormat.KeyWidth) ? fmt.GetInteger(MediaFormat.KeyWidth) : 0;
        int fh = fmt.ContainsKey(MediaFormat.KeyHeight) ? fmt.GetInteger(MediaFormat.KeyHeight) : 0;
        int cl = 0, ctop = 0, vw = fw, vh = fh;
        if (fmt.ContainsKey("crop-left") && fmt.ContainsKey("crop-right"))
        {
            cl = fmt.GetInteger("crop-left");
            vw = fmt.GetInteger("crop-right") + 1 - cl;
        }
        if (fmt.ContainsKey("crop-top") && fmt.ContainsKey("crop-bottom"))
        {
            ctop = fmt.GetInteger("crop-top");
            vh = fmt.GetInteger("crop-bottom") + 1 - ctop;
        }
        if (vw > 0 && vh > 0)
        {
            _cropLeft = cl;
            _cropTop = ctop;
            _visibleWidth = vw;
            _visibleHeight = vh;
        }

        // 显示旋转（KEY_ROTATION = "rotation-degrees"，由 MediaExtractor 从容器 tkhd 旋转矩阵填入输出格式）。
        // 平台契约：MediaCodec 输出 buffer 的 width/height 永远是「旋转前（编码）」尺寸，真实显示尺寸
        // 在 90/270 度 时需交换宽高。当前 VideoFrame 不携带 rotation，渲染端按编码尺寸呈现——
        // 若视频带 90/270 度 旋转（竖屏拍摄的横屏内容），将出现方向错乱/溢出观感。此处先读取诊断，
        // 供设备上确认旋转角度，再决定是否在解码端交换显示宽高 + 透传 rotation 给渲染端旋转。
        // 注：KEY_ROTATION 常量 MS Learn 标注仅 API 23+ 受支持（CA1416），故统一用字符串键读取以覆盖全版本。
        int rotationDeg = fmt.ContainsKey("rotation-degrees") ? fmt.GetInteger("rotation-degrees") : 0;
        _rotationDegrees = rotationDeg;

        // 色彩空间（可选键，API 24+）：渲染端据以选择 YUV->RGB 矩阵。低版本/缺失时回退 Unspecified。
        int cs = -1, cr = -1, ctr = -1;
        if (OperatingSystem.IsAndroidVersionAtLeast(24))
        {
            if (fmt.ContainsKey(MediaFormat.KeyColorStandard)) cs = fmt.GetInteger(MediaFormat.KeyColorStandard);
            if (fmt.ContainsKey(MediaFormat.KeyColorRange)) cr = fmt.GetInteger(MediaFormat.KeyColorRange);
            if (fmt.ContainsKey(MediaFormat.KeyColorTransfer)) ctr = fmt.GetInteger(MediaFormat.KeyColorTransfer);
        }
        _colorInfo = new VideoColorInfo(
            AndroidCodecMaps.ColorStandardFromNdk(cs),
            AndroidCodecMaps.ColorRangeFromNdk(cr),
            AndroidCodecMaps.ColorTransferFromNdk(ctr));

        _logger.LogInformation(
            "[ANDROID-VID] 输出格式: 帧={FW}x{FH} 可见={VW}x{VH} crop=({CL},{CT}) 旋转={Rot}° 色彩={Color}",
            fw, fh, _visibleWidth, _visibleHeight, _cropLeft, _cropTop, _rotationDegrees, _colorInfo);
    }
}
