using LingFan.Media.Abstractions;

namespace ProbeShared;

/// <summary>紧凑排列的 CPU 像素快照，用于比较 GPU 副本与独立副本的原始平面。</summary>
/// <param name="Width">帧宽度（像素）。</param>
/// <param name="Height">帧高度（像素）。</param>
/// <param name="Format">原始像素格式。</param>
/// <param name="Planes">不含行尾填充的平面字节序列。</param>
internal sealed record PixelSnapshot(int Width, int Height, PixelFormat Format, IReadOnlyList<byte[]> Planes)
{
    /// <summary>从纹理回读结果复制有效像素，忽略行尾 padding。</summary>
    /// <param name="readback">待复制的回读结果。</param>
    /// <returns>与回读数据生命周期无关的紧凑快照。</returns>
    public static PixelSnapshot From(GpuTextureReadback readback)
        => From(readback.Width, readback.Height, readback.Format, readback.Data.Span, readback.Stride);

    /// <summary>从 CPU 资源复制有效像素，忽略行尾 padding。</summary>
    /// <param name="resource">待复制的软件资源。</param>
    /// <returns>与资源生命周期无关的紧凑快照。</returns>
    public static PixelSnapshot From(ISoftwareFrameResource resource)
        => From(resource.Width, resource.Height, resource.Format, resource.ReadOnlyData.Span, resource.Stride);

    private static PixelSnapshot From(int width, int height, PixelFormat format,
        ReadOnlySpan<byte> source, int stride)
    {
        if (width <= 0 || height <= 0)
            throw new InvalidOperationException($"像素尺寸无效：{width}x{height}。");

        (int Width, int Height, int RowBytes)[] layout = format switch
        {
            PixelFormat.NV12 => [(width, height, width), ((width + 1) / 2, (height + 1) / 2, (width + 1) & ~1)],
            PixelFormat.P010 => [(width, height, width * 2), ((width + 1) / 2, (height + 1) / 2, ((width + 1) & ~1) * 2)],
            PixelFormat.BGRA32 or PixelFormat.RGBA32 => [(width, height, checked(width * 4))],
            _ => throw new NotSupportedException($"像素比较不支持格式 {format}。"),
        };
        var planes = new List<byte[]>(layout.Length);
        int offset = 0;
        for (int plane = 0; plane < layout.Length; plane++)
        {
            (int planeWidth, int planeHeight, int rowBytes) = layout[plane];
            if (planeWidth <= 0 || planeHeight <= 0 || rowBytes <= 0)
                throw new InvalidOperationException($"格式 {format} 的平面布局无效。");
            int planeStride = plane == 0 || stride != layout[0].RowBytes ? stride : rowBytes;
            if (planeStride < rowBytes)
                throw new InvalidOperationException($"平面 {plane} 的行宽 {planeStride} 小于有效字节数 {rowBytes}。");
            byte[] packed = new byte[checked(rowBytes * planeHeight)];
            for (int row = 0; row < planeHeight; row++)
            {
                ReadOnlySpan<byte> line = source.Slice(offset + row * planeStride, rowBytes);
                line.CopyTo(packed.AsSpan(row * rowBytes, rowBytes));
            }
            offset += planeStride * planeHeight;
            planes.Add(packed);
        }
        return new PixelSnapshot(width, height, format, planes);
    }

    /// <summary>比较尺寸、格式和每个原始平面的有效字节。</summary>
    /// <param name="other">另一个像素快照。</param>
    /// <param name="reason">不相等时的具体原因；相等时为 null。</param>
    /// <returns>全部有效字节相同返回 true。</returns>
    public bool Matches(PixelSnapshot other, out string? reason)
    {
        if (Width != other.Width || Height != other.Height || Format != other.Format ||
            Planes.Count != other.Planes.Count)
        {
            reason = $"布局不符：{Width}x{Height}/{Format}/{Planes.Count} 平面，" +
                $"副本为 {other.Width}x{other.Height}/{other.Format}/{other.Planes.Count} 平面";
            return false;
        }
        for (int plane = 0; plane < Planes.Count; plane++)
        {
            if (Planes[plane].AsSpan().SequenceEqual(other.Planes[plane])) continue;
            int mismatch = Planes[plane].Zip(other.Planes[plane]).Count(pair => pair.First != pair.Second);
            reason = $"平面 {plane} 有 {mismatch} 个字节不同";
            return false;
        }
        reason = null;
        return true;
    }
}
