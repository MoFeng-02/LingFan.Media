using System.Runtime.InteropServices;
using LingFan.Media.GPUShare.D3D11;

namespace LingFan.Media.UI.Maui.Platforms.Windows.Presenters;

// BgraGpuConverter 的资源构建职责段（部分类，按职责拆分，编译期等价）。
// 转换主流程与生命周期在主文件。
internal sealed unsafe partial class BgraGpuConverter
{
    /// <summary>按需建立视频处理器（输入尺寸变化时重建）。</summary>
    /// <param name="texWidth">输入纹理实际宽（含填充）。</param>
    /// <param name="texHeight">输入纹理实际高（含填充）。</param>
    /// <param name="frameWidth">帧显示宽。</param>
    /// <param name="frameHeight">帧显示高。</param>
    private void EnsureProcessor(int texWidth, int texHeight, int frameWidth, int frameHeight)
    {
        if (_processor != IntPtr.Zero && _outputWidth == frameWidth && _outputHeight == frameHeight)
            return;

        ReleaseProcessor();

        var contentDesc = new D3D11VideoProcessorContentDescription
        {
            InputFrameFormat = FrameFormatProgressive,
            InputFrameRate = new DxgiRational { Numerator = 30, Denominator = 1 },
            // 输入用纹理实际尺寸：驱动据此校验输入视图，用帧尺寸会 E_INVALIDARG。
            InputWidth = (uint)texWidth,
            InputHeight = (uint)texHeight,
            OutputFrameRate = new DxgiRational { Numerator = 30, Denominator = 1 },
            OutputWidth = (uint)frameWidth,
            OutputHeight = (uint)frameHeight,
            Usage = 0, // D3D11_VIDEO_USAGE_PLAYBACK_NORMAL
        };

        IntPtr enumerator = D3D11Interop.CreateVideoProcessorEnumerator(_videoDevicePtr, contentDesc);
        if (enumerator == IntPtr.Zero)
            throw new NotSupportedException(
                $"创建视频处理器枚举器失败（输入 {texWidth}x{texHeight} -> 输出 {frameWidth}x{frameHeight}）。");

        IntPtr processor = IntPtr.Zero;
        try
        {
            // 不固定枚举索引 0：部分驱动上索引 0「创建成功但无 NV12 到 BGRA 能力」。
            // 逐个尝试直到成功（上限取自驱动报告的处理器数量）。
            var caps = D3D11Interop.GetVideoProcessorCaps(enumerator);
            uint count = caps.RateConversionCapsCount == 0 ? 1u : caps.RateConversionCapsCount;
            for (uint i = 0; i < count && processor == IntPtr.Zero; i++)
            {
                try
                {
                    processor = D3D11Interop.CreateVideoProcessor(_videoDevicePtr, enumerator, i);
                }
                catch (COMException)
                {
                    // 该索引不可用，继续下一个。
                }
            }

            if (processor == IntPtr.Zero)
                throw new NotSupportedException("驱动未提供可用的视频处理器（NV12 到 BGRA 转换不可用）。");

            // Blt 前置三项状态：帧格式、流色彩空间、输出色彩空间。缺任一项，部分驱动会输出绿屏。
            D3D11Interop.VideoProcessorSetStreamFrameFormat(_videoContextPtr, processor, 0, FrameFormatProgressive);
            D3D11Interop.VideoProcessorSetStreamColorSpace(
                _videoContextPtr, processor, 0,
                new D3D11VideoProcessorColorSpace { Value = StreamColorSpaceBt709 });
            D3D11Interop.VideoProcessorSetOutputColorSpace(
                _videoContextPtr, processor,
                new D3D11VideoProcessorColorSpace { Value = OutputColorSpaceFullRange });
        }
        catch
        {
            if (processor != IntPtr.Zero)
                D3D11Interop.Release(processor);
            D3D11Interop.Release(enumerator);
            throw;
        }

        _enumerator = enumerator;
        _processor = processor;
        _outputWidth = frameWidth;
        _outputHeight = frameHeight;
        _logger?.LogDebug("视频处理器已建立（输入 {IW}x{IH} -> 输出 {OW}x{OH}）。",
            texWidth, texHeight, frameWidth, frameHeight);
    }

    /// <summary>按需建立（或重建）BGRA 输出纹理。</summary>
    /// <param name="width">宽。</param>
    /// <param name="height">高。</param>
    private void EnsureOutputTexture(int width, int height)
    {
        if (_outputTexture != IntPtr.Zero)
        {
            var existing = D3D11Interop.GetTexture2DDesc(_outputTexture);
            if ((int)existing.Width == width && (int)existing.Height == height)
                return;

            D3D11Interop.Release(_outputTexture);
            _outputTexture = IntPtr.Zero;
        }

        var desc = new D3D11Texture2DDesc
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = D3D11Interop.FormatB8G8R8A8Unorm,
            SampleDesc = new DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = 0, // D3D11_USAGE_DEFAULT
            BindFlags = D3D11Interop.BindRenderTarget | D3D11Interop.BindShaderResource,
            CPUAccessFlags = 0,
            // 同设备使用：不共享、不加 KeyedMutex（共享会让驱动走跨设备路径，反而更慢）。
            MiscFlags = 0,
        };

        _outputTexture = D3D11Interop.CreateTexture2D(_devicePtr, desc);
        if (_outputTexture == IntPtr.Zero)
            throw new NotSupportedException($"创建 BGRA 输出纹理失败（{width}x{height}）。");
    }

    /// <summary>释放处理器与枚举器。</summary>
    private void ReleaseProcessor()
    {
        if (_processor != IntPtr.Zero)
        {
            D3D11Interop.Release(_processor);
            _processor = IntPtr.Zero;
        }

        if (_enumerator != IntPtr.Zero)
        {
            D3D11Interop.Release(_enumerator);
            _enumerator = IntPtr.Zero;
        }
    }
}