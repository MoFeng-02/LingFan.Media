using System.Runtime.InteropServices;
using LingFan.Media.Abstractions;

namespace LingFan.Media.OpenHarmonyDecodeProbe;

/// <summary>
/// 软件帧 RGBA 转换与共享缓冲（探针上屏用）。
/// 解码帧在事件回调内转 RGBA 写入钉扎缓冲，ArkTS 侧经 PixelMap 渲染到 Image 组件
/// （绕开模拟器 NativeWindow HandleOpt 实现缺陷）。
/// </summary>
internal static class ProbeSurface
{
    private static byte[] s_rgba = Array.Empty<byte>();
    private static GCHandle s_pin;
    private static int s_width;
    private static int s_height;
    private static long s_frameSeq;

    /// <summary>最新帧序号（ArkTS 轮询比对）。</summary>
    public static long FrameSeq => Interlocked.Read(ref s_frameSeq);

    /// <summary>帧宽。</summary>
    public static int Width => s_width;

    /// <summary>帧高。</summary>
    public static int Height => s_height;

    /// <summary>RGBA 缓冲指针（钉扎，ArkTS 经 napi external 借用）。</summary>
    public static nint BufferPtr => s_pin.IsAllocated ? s_pin.AddrOfPinnedObject() : nint.Zero;

    /// <summary>把 NV12 软件帧转 RGBA 写入共享缓冲（事件回调内同步调用）。</summary>
    /// <param name="frame">视频帧。</param>
    public static void Publish(VideoFrame frame)
    {
        if (frame.Resource is not ISoftwareFrameResource sw || frame.Format != PixelFormat.NV12) return;
        int w = frame.Width, h = frame.Height;
        int size = w * h * 4;
        if (s_rgba.Length < size)
        {
            if (s_pin.IsAllocated) s_pin.Free();
            s_rgba = new byte[size];
            s_pin = GCHandle.Alloc(s_rgba, GCHandleType.Pinned);
        }
        int stride = sw.Stride > 0 ? sw.Stride : w;
        Nv12ToRgba(sw.ReadOnlyData.Span, w, h, stride, s_rgba);
        s_width = w;
        s_height = h;
        Interlocked.Increment(ref s_frameSeq);
    }

    /// <summary>NV12 转 RGBA（BT.601 有限范围；探针上屏用，色彩精修属后续批次）。</summary>
    private static void Nv12ToRgba(ReadOnlySpan<byte> nv12, int w, int h, int stride, byte[] rgba)
    {
        int uvOffset = stride * h;
        for (int y = 0; y < h; y++)
        {
            int srcRow = y * stride;
            int uvRow = uvOffset + (y / 2) * stride;
            int dstRow = y * w * 4;
            for (int x = 0; x < w; x++)
            {
                int Y = nv12[srcRow + x];
                int uv = nv12[uvRow + (x & ~1)];
                int vu = nv12[uvRow + (x & ~1) + 1];
                int c = Y - 16, d = uv - 128, e = vu - 128;
                int r = (298 * c + 409 * e + 128) >> 8;
                int g = (298 * c - 100 * d - 208 * e + 128) >> 8;
                int b = (298 * c + 516 * d + 128) >> 8;
                int o = dstRow + x * 4;
                rgba[o] = (byte)Math.Clamp(r, 0, 255);
                rgba[o + 1] = (byte)Math.Clamp(g, 0, 255);
                rgba[o + 2] = (byte)Math.Clamp(b, 0, 255);
                rgba[o + 3] = 255;
            }
        }
    }
}
