using System.Runtime.InteropServices;
using Android.Graphics;
using Android.Media;
using Android.Views;
using Java.Nio;
using LingFan.Media.GPUShare.Android; // AndroidHardwareBufferFrameResource（跨 GPU API 中立帧 DTO，消费方向：Backends->GPUShare.Android）
using LingFan.Media.Backends.MediaCodec.Bridge; // AndroidAhbRgbaBridge（解码侧 GLES/EGL->AHB 桥接，本工程 Bridge/）
using AndroidMediaCodec = Android.Media.MediaCodec;
using PixelFormat = LingFan.Media.Abstractions.PixelFormat;

namespace LingFan.Media.Backends.MediaCodec.Decoders;

// AndroidVideoDecoder 的编解码器获取与释放段（TryAcquireCodec/ReleaseCodec），部分类，由 AndroidVideoDecoder.FrameExtract.cs 按职责拆分，编译期等价。
internal sealed partial class AndroidVideoDecoder
{

}
