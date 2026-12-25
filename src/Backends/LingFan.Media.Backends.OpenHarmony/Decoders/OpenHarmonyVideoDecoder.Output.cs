using LingFan.Media.Backends.OpenHarmony.Interop;

namespace LingFan.Media.Backends.OpenHarmony.Decoders;

/// <summary>
/// 输出格式与帧提取分部：输出描述解析（stride/sliceHeight/可见区/像素格式/色彩）与
/// NV12/I420 到紧凑布局的 CPU 拷贝。
/// </summary>
internal sealed unsafe partial class OpenHarmonyVideoDecoder
{
    /// <summary>首帧前读取输出描述（宽高/stride/sliceHeight/像素格式/色彩键）。</summary>
    private void EnsureOutputFormat()
    {
        if (_outputFormatRead) return;
        nint fmt = OhosVideoDecoder.OH_VideoDecoder_GetOutputDescription(_codec);
        if (fmt == nint.Zero)
        {
            // 输出描述暂不可用：按配置宽高紧凑布局兜底（首帧后再读）。
            _visibleWidth = _settings.Width ?? 0;
            _visibleHeight = _settings.Height ?? 0;
            _stride = _visibleWidth;
            _sliceHeight = _visibleHeight;
            return;
        }
        try
        {
            int w = 0, h = 0;
            OhosMediaCore.OH_AVFormat_GetIntValue(fmt, OhosMediaKeys.Width, out w);
            OhosMediaCore.OH_AVFormat_GetIntValue(fmt, OhosMediaKeys.Height, out h);
            // picWidth/picHeight 是解码可见区（优先）；缺失退回 width/height。
            int picW = 0, picH = 0;
            OhosMediaCore.OH_AVFormat_GetIntValue(fmt, OhosMediaKeys.VideoPictureWidth, out picW);
            OhosMediaCore.OH_AVFormat_GetIntValue(fmt, OhosMediaKeys.VideoPictureHeight, out picH);
            _visibleWidth = picW > 0 ? picW : (w > 0 ? w : _settings.Width ?? 0);
            _visibleHeight = picH > 0 ? picH : (h > 0 ? h : _settings.Height ?? 0);

            int stride = 0, slice = 0;
            OhosMediaCore.OH_AVFormat_GetIntValue(fmt, OhosMediaKeys.VideoStride, out stride);
            OhosMediaCore.OH_AVFormat_GetIntValue(fmt, OhosMediaKeys.VideoSliceHeight, out slice);
            _stride = stride > 0 ? stride : w;
            _sliceHeight = slice > 0 ? slice : h;

            bool pfRead = OhosMediaCore.OH_AVFormat_GetIntValue(fmt, OhosMediaKeys.PixelFormat, out int pf);
            if (pfRead)
                _outputPixelFormat = (OhosAvPixelFormat)pf switch
                {
                    OhosAvPixelFormat.Nv12 => PixelFormat.NV12,
                    OhosAvPixelFormat.Nv21 => PixelFormat.NV21,
                    OhosAvPixelFormat.YuvI420 => PixelFormat.YUV420P,
                    OhosAvPixelFormat.Rgba => PixelFormat.RGBA32,
                    _ => PixelFormat.NV12,
                };

            _colorInfo = ReadColorInfo(fmt);
            _outputFormatRead = true;
            _logger.LogInformation(
                "[OHOS-VID] 输出格式：可见 {W}x{H} stride={Stride} slice={Slice} 格式={Format} pfRead={PfRead} pfRaw={PfRaw} 键宽高={KeyW}x{KeyH} 键可见={PicW}x{PicH} 色彩={Color}",
                _visibleWidth, _visibleHeight, _stride, _sliceHeight, _outputPixelFormat, pfRead, pfRead ? pf : -1,
                w, h, picW, picH, _colorInfo);
        }
        finally
        {
            OhosMediaCore.OH_AVFormat_Destroy(fmt);
        }
    }

    private static VideoColorInfo ReadColorInfo(nint fmt)
    {
        var standard = ColorStandard.Unspecified;
        var range = ColorRange.Unspecified;
        var transfer = ColorTransfer.Unspecified;

        if (OhosMediaCore.OH_AVFormat_GetIntValue(fmt, OhosMediaKeys.MatrixCoefficients, out int matrix))
            standard = matrix switch
            {
                1 => ColorStandard.Bt709,
                5 or 6 => ColorStandard.Bt601,
                9 or 10 => ColorStandard.Bt2020,
                _ => ColorStandard.Unspecified,
            };
        if (OhosMediaCore.OH_AVFormat_GetIntValue(fmt, OhosMediaKeys.RangeFlag, out int rangeFlag))
            range = rangeFlag == 1 ? ColorRange.Full : ColorRange.Limited;
        if (OhosMediaCore.OH_AVFormat_GetIntValue(fmt, OhosMediaKeys.TransferCharacteristics, out int tc))
            transfer = tc switch
            {
                8 => ColorTransfer.Linear,
                16 => ColorTransfer.St2084,
                18 => ColorTransfer.Hlg,
                _ => ColorTransfer.SdrVideo,
            };
        return new VideoColorInfo(standard, range, transfer);
    }

    /// <summary>从输出缓冲提取一帧（按 stride/sliceHeight 去对齐，拷贝到紧凑布局）。</summary>
    private VideoFrame? ExtractFrame(nint buffer, in OhosAvBufferAttr attr)
    {
        nint addr = OhosMediaCore.OH_AVBuffer_GetAddr(buffer);
        if (addr == nint.Zero) return null;
        addr += attr.Offset;

        int w = _visibleWidth, h = _visibleHeight;
        if (w <= 0 || h <= 0) return null;
        int stride = _stride > 0 ? _stride : w;
        int slice = _sliceHeight > 0 ? _sliceHeight : h;

        var pts = attr.Pts >= 0 ? TimeSpan.FromTicks(attr.Pts * 10) : TimeSpan.Zero;
        bool key = (attr.Flags & (uint)OhosAvBufferFlags.SyncFrame) != 0;
        // 帧时长：优先读输出缓冲级参数（输入包经 BUFFER_DURATION 透传），缺失时按轨道帧率推算。
        var duration = TimeSpan.Zero;
        nint param = OhosMediaCore.OH_AVBuffer_GetParameter(buffer);
        if (param != nint.Zero)
        {
            try
            {
                if (OhosMediaCore.OH_AVFormat_GetLongValue(param, OhosMediaKeys.BufferDuration, out long durUs) && durUs > 0)
                    duration = TimeSpan.FromTicks(durUs * 10);
            }
            finally
            {
                OhosMediaCore.OH_AVFormat_Destroy(param);
            }
        }
        if (duration == TimeSpan.Zero && _frameDurationHint > TimeSpan.Zero)
            duration = _frameDurationHint;

        switch (_outputPixelFormat)
        {
            case PixelFormat.NV12:
            case PixelFormat.NV21:
            {
                int ySize = w * h;
                int uvSize = w * (h / 2);
                var res = new SoftwareFrameResource(w, h, _outputPixelFormat, ySize + uvSize);
                Span<byte> dst = res.Data.Span;
                byte* src = (byte*)addr;
                for (int r = 0; r < h; r++)
                    new ReadOnlySpan<byte>(src + (long)r * stride, w).CopyTo(dst.Slice(r * w, w));
                // UV 平面起点按 sliceHeight 对齐（不是可见高度）。
                byte* uv = src + (long)stride * slice;
                for (int r = 0; r < h / 2; r++)
                    new ReadOnlySpan<byte>(uv + (long)r * stride, w).CopyTo(dst.Slice(ySize + r * w, w));
                res.SetColorInfo(_colorInfo);
                return new VideoFrame(w, h, _outputPixelFormat, res, pts, duration, key, _colorInfo);
            }
            case PixelFormat.YUV420P:
            {
                int ySize = w * h;
                int cSize = (w / 2) * (h / 2);
                var res = new SoftwareFrameResource(w, h, PixelFormat.YUV420P, ySize + cSize * 2);
                Span<byte> dst = res.Data.Span;
                byte* src = (byte*)addr;
                for (int r = 0; r < h; r++)
                    new ReadOnlySpan<byte>(src + (long)r * stride, w).CopyTo(dst.Slice(r * w, w));
                byte* u = src + (long)stride * slice;
                byte* v = u + (long)(stride / 2) * (slice / 2);
                for (int r = 0; r < h / 2; r++)
                    new ReadOnlySpan<byte>(u + (long)r * (stride / 2), w / 2).CopyTo(dst.Slice(ySize + r * (w / 2), w / 2));
                for (int r = 0; r < h / 2; r++)
                    new ReadOnlySpan<byte>(v + (long)r * (stride / 2), w / 2).CopyTo(dst.Slice(ySize + cSize + r * (w / 2), w / 2));
                res.SetColorInfo(_colorInfo);
                return new VideoFrame(w, h, PixelFormat.YUV420P, res, pts, duration, key, _colorInfo);
            }
            case PixelFormat.RGBA32:
            {
                int size = w * h * 4;
                var res = new SoftwareFrameResource(w, h, PixelFormat.RGBA32, size);
                Span<byte> dst = res.Data.Span;
                byte* src = (byte*)addr;
                for (int r = 0; r < h; r++)
                    new ReadOnlySpan<byte>(src + (long)r * stride, w * 4).CopyTo(dst.Slice(r * w * 4, w * 4));
                return new VideoFrame(w, h, PixelFormat.RGBA32, res, pts, duration, key);
            }
            default:
                _logger.LogWarning("[OHOS-VID] 不支持的输出像素格式 {Format}，丢弃帧", _outputPixelFormat);
                return null;
        }
    }
}
