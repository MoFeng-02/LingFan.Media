namespace LingFan.Media.Formats.MP4.Tracks;

/// <summary>tkhd（轨道头）解析结果：仅保留本实现消费的字段。</summary>
/// <param name="TrackId">容器内轨道 ID（非 0）。</param>
/// <param name="Duration">轨道时长（影片 timescale 单位）。</param>
/// <param name="Width">显示宽度（16.16 定点的整数部分；音频轨为 0）。</param>
/// <param name="Height">显示高度（同上）。</param>
/// <param name="RotationDegrees">变换矩阵推出的显示旋转角（0/90/180/270；非直角形态归 0）。</param>
internal readonly record struct TrackHeader(uint TrackId, ulong Duration, int Width, int Height, int RotationDegrees);

/// <summary>
/// tkhd 解析（ISO/IEC 14496-12 第 8.3.2 节）：宽高为 16.16 定点；末尾 3x3 变换矩阵
/// 携带显示旋转（手机竖拍视频常见 90/270）。
/// </summary>
internal static class TrackHeaderParser
{
    /// <summary>解析 tkhd 载荷。</summary>
    /// <param name="payload">tkhd box 载荷（自 version 起）。</param>
    /// <exception cref="NotSupportedException">载荷截断。</exception>
    public static TrackHeader Parse(ReadOnlySpan<byte> payload)
    {
        var r = new Container.PayloadReader(payload);
        byte version = r.ReadFullBoxHeader();
        r.Skip(version == 1 ? 16 : 8);  // creation_time + modification_time
        uint trackId = r.ReadU32();
        r.Skip(4);                       // reserved
        ulong duration = r.ReadVersionedTime(version);
        r.Skip(8);                       // reserved[2]
        r.Skip(2 + 2 + 2 + 2);           // layer / alternate_group / volume / reserved
        int a = r.ReadI32();             // matrix[0]（16.16）
        int b = r.ReadI32();             // matrix[1]
        r.Skip(4);                       // matrix[2]（2.30，本实现不消费）
        int c = r.ReadI32();             // matrix[3]
        int d = r.ReadI32();             // matrix[4]
        r.Skip(4);                       // matrix[5]
        r.Skip(4 + 4 + 4);               // matrix[6..8]
        int width = r.ReadI32() >> 16;   // 16.16 定点取整数部分
        int height = r.ReadI32() >> 16;

        return new TrackHeader(trackId, duration, width, height, MatrixRotation(a, b, c, d));
    }

    /// <summary>由 2x2 线性部分判定直角旋转（16.16 定点：0x00010000=1.0）。</summary>
    /// <param name="a">matrix[0]。</param>
    /// <param name="b">matrix[1]。</param>
    /// <param name="c">matrix[3]。</param>
    /// <param name="d">matrix[4]。</param>
    private static int MatrixRotation(int a, int b, int c, int d)
    {
        const int one = 0x00010000;
        if (a == one && b == 0 && c == 0 && d == one) return 0;
        if (a == 0 && b == one && c == -one && d == 0) return 90;
        if (a == -one && b == 0 && c == 0 && d == -one) return 180;
        if (a == 0 && b == -one && c == one && d == 0) return 270;
        return 0; // 非直角/缩放形态：当前不做一般矩阵分解，按无旋转处理
    }
}