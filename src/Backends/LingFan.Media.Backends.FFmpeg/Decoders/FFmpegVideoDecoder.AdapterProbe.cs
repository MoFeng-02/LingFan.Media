using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.FFmpeg.Interop;
using LingFan.Media.Backends.FFmpeg.Models;
using LingFan.Media.Backends.FFmpeg.SafeHandles;

namespace LingFan.Media.Backends.FFmpeg.Decoders;

// FFmpegVideoDecoder 的适配器探测段（ProbeAdapterDecodeCapability），部分类，由 FFmpegVideoDecoder.Init.cs 按职责拆分，编译期等价。
internal sealed partial class FFmpegVideoDecoder
{
    /// <summary>
    /// 在候选适配器上创建临时 D3D11 设备并验证真实解码能力（profile->NV12 表面分配）。
    /// 供「渲染侧对齐提示」采纳前把关：提示卡无解码引擎时返回 false，调用方回落自身选卡策略。
    /// </summary>
    /// <param name="adapterPtr">候选 DXGI 适配器指针（所有权不变，本方法不释放）。</param>
    /// <param name="codec">要解码的视频编码（决定验证哪个 DXVA profile）。</param>
    /// <returns>该适配器具备此编码的硬解能力时为 <see langword="true"/>。</returns>
    private bool ProbeAdapterDecodeCapability(IntPtr adapterPtr, VideoCodec codec)
    {
        IntPtr device = IntPtr.Zero;
        IntPtr context = IntPtr.Zero;
        try
        {
            LingFan.Media.GPUShare.D3D11.D3D11Interop.D3D11CreateDeviceOnAdapter(adapterPtr, out device, out context);
            Guid profile = codec switch
            {
                VideoCodec.H265 => LingFan.Media.GPUShare.D3D11.D3D11DecodeCapability.ProfileHevcVldMain,
                _ => LingFan.Media.GPUShare.D3D11.D3D11DecodeCapability.ProfileH264VldNoFgt,
            };
            bool supported = LingFan.Media.GPUShare.D3D11.D3D11DecodeCapability.SupportsDecodeToNv12(device, profile);
            if (!supported && codec == VideoCodec.H265)
            {
                // Main 不支持再试 Main10：部分设备只暴露 10bit profile（能力面随驱动而异）。
                supported = LingFan.Media.GPUShare.D3D11.D3D11DecodeCapability.SupportsDecodeToNv12(
                    device, LingFan.Media.GPUShare.D3D11.D3D11DecodeCapability.ProfileHevcVldMain10);
            }
            return supported;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "对齐提示适配器解码能力探测失败，按不支持处理");
            return false;
        }
        finally
        {
            if (context != IntPtr.Zero)
                LingFan.Media.GPUShare.D3D11.D3D11Interop.Release(context);
            if (device != IntPtr.Zero)
                LingFan.Media.GPUShare.D3D11.D3D11Interop.Release(device);
        }
    }
}
