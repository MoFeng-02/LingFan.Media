using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using LingFan.Media.Abstractions;

namespace MediaCorrectnessProbe;

/// <summary>
/// 零依赖的像素/PCM 工具：NV12->RGBA、面积平均下采样、拼贴、极简 PNG 编码、PCM->单声道浮点。
/// </summary>
/// <remarks>
/// 与 <c>MediaCorrectnessProbeTests</c> 中的同名实现保持一致（刻意复制而非抽公共库：
/// 最小程序应<b>自包含</b>，避免共享层变更把探针一起带偏，削弱其"独立第三方证据"的地位）。
/// </remarks>
internal static partial class ImageUtil
{
    /// <summary>亮度统计累加器。</summary>
    internal sealed class LumaStats
    {
        public int Min = 255;
        public int Max;
        public long Sum;
        public long SumSq;
        public long Count;

        public double Mean => Count > 0 ? (double)Sum / Count : 0;
        public double Std => Count > 1 ? Math.Sqrt(Math.Max(0, (double)SumSq / Count - Mean * Mean)) : 0;
    }

    /// <summary>把若干帧拼成联系表 PNG（最多 12 格，4 列），同时累计亮度统计。</summary>
    internal static void BuildContactSheet(
        List<(byte[] Nv12, int W, int H, TimeSpan Ts)> frames, string path, LumaStats luma)
    {
        int count = Math.Min(frames.Count, 12);
        int step = Math.Max(1, frames.Count / count);
        var picked = new List<(byte[] Nv12, int W, int H)>();
        for (int i = 0; i < count; i++)
        {
            var f = frames[Math.Min(i * step, frames.Count - 1)];
            picked.Add((f.Nv12, f.W, f.H));
        }

        int cellW = Math.Min(picked.Min(p => p.W), 320);
        int cellH = (int)Math.Round(picked[0].H * (double)cellW / picked[0].W);
        int cols = Math.Min(4, count);
        int rows = (int)Math.Ceiling((double)count / cols);
        int sheetW = cols * cellW, sheetH = rows * cellH;

        var sheet = new byte[sheetW * sheetH * 4];
        for (int i = 0; i < picked.Count; i++)
        {
            var (nv12, w, h) = picked[i];
            var full = new byte[w * h * 4];
            Nv12ToRgba(nv12, w, h, full, luma);
            var cell = ScaleRgbaBox(full, w, h, cellW, cellH);
            Blit(cell, cellW, cellH, sheet, sheetW, sheetH, (i % cols) * cellW, (i / cols) * cellH);
        }
        Png.EncodeRgba(path, sheetW, sheetH, sheet);
    }

    /// <summary>绘制音频波形 PNG（峰值包络），返回整体 RMS 与峰值（归一化 正负 1.0）。</summary>
    internal static (double Rms, double Peak) BuildWaveform(
        List<(byte[] Pcm, int Rate, int Ch, SampleFormat Fmt, TimeSpan Ts)> audios, string path)
    {
        const int maxSamples = 600_000;
        var mono = new float[maxSamples];
        int n = 0;
        foreach (var a in audios)
        {
            if (n >= maxSamples) break;
            AppendMono(a.Pcm, a.Fmt, a.Ch, mono, ref n, maxSamples);
        }

        double sumSq = 0, peak = 0;
        for (int i = 0; i < n; i++)
        {
            double v = mono[i];
            sumSq += v * v;
            double av = Math.Abs(v);
            if (av > peak) peak = av;
        }
        double rms = n > 0 ? Math.Sqrt(sumSq / n) : 0;

        const int W = 1000, H = 220, mid = H / 2;
        var img = new byte[W * H * 4];
        for (int p = 0; p < W * H; p++)
        {
            img[p * 4] = 24; img[p * 4 + 1] = 26; img[p * 4 + 2] = 32; img[p * 4 + 3] = 255;
        }
        // 中线（便于肉眼看出"整段静音"与"有信号"）
        for (int c = 0; c < W; c++)
        {
            int o = (mid * W + c) * 4;
            img[o] = 70; img[o + 1] = 74; img[o + 2] = 84;
        }
        if (n > 0)
        {
            for (int c = 0; c < W; c++)
            {
                int s0 = (int)((long)c * n / W);
                int s1 = Math.Max(s0 + 1, (int)((long)(c + 1) * n / W));
                double colPeak = 0;
                for (int s = s0; s < s1 && s < n; s++)
                {
                    double av = Math.Abs(mono[s]);
                    if (av > colPeak) colPeak = av;
                }
                int yHalf = Math.Min((int)(colPeak * (mid - 2)), mid - 2);
                for (int y = mid - yHalf; y <= mid + yHalf; y++)
                {
                    if (y < 0 || y >= H) continue;
                    int o = (y * W + c) * 4;
                    img[o] = 80; img[o + 1] = 200; img[o + 2] = 140; img[o + 3] = 255;
                }
            }
        }
        Png.EncodeRgba(path, W, H, img);
        return (rms, peak);
    }

    internal static void Nv12ToRgba(ReadOnlySpan<byte> nv12, int w, int h, Span<byte> rgba, LumaStats luma)
    {
        int ySize = w * h;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int yi = y * w + x;
                int ui = ySize + (y / 2) * w + (x / 2) * 2;
                int Y = nv12[yi], U = nv12[ui], V = nv12[ui + 1];
                int c = Y - 16, d = U - 128, e = V - 128;
                int o = yi * 4;
                rgba[o] = (byte)Clamp((298 * c + 409 * e + 128) >> 8);
                rgba[o + 1] = (byte)Clamp((298 * c - 100 * d - 208 * e + 128) >> 8);
                rgba[o + 2] = (byte)Clamp((298 * c + 516 * d + 128) >> 8);
                rgba[o + 3] = 255;

                if (Y < luma.Min) luma.Min = Y;
                if (Y > luma.Max) luma.Max = Y;
                luma.Sum += Y;
                luma.SumSq += (long)Y * Y;
                luma.Count++;
            }
        }
    }

    /// <summary>
    /// 紧凑 BGRA32 -> NV12（BT.601 有限范围），用于把 GPU 回读帧纳入既有 NV12 校验与联系表。
    /// </summary>
    /// <remarks>
    /// GPU 零拷贝帧本身没有 CPU 像素，回读得到的始终是 BGRA32。为了让「亮度变化」「联系表」
    /// 「Y 平面方向性体检」这些既有断言对 GPU 帧同样生效，此处按解码器输出语义重建一份 NV12：
    /// Y 取 BT.601 有限范围（16~235）的加权值，U/V 取 2x2 块平均后按 128 偏移存放。
    /// 该重建只服务于探针校验，不参与播放，故不追求与原始码流比特一致。
    /// </remarks>
    /// <param name="bgra">BGRA32 像素（紧凑或带行填充均可，由 <paramref name="stride"/> 指定）。</param>
    /// <param name="w">宽度（像素）。</param>
    /// <param name="h">高度（像素）。</param>
    /// <param name="stride">每行字节数（= 宽度 x 4 时表示紧凑）。</param>
    /// <returns>NV12 数据（长度 = w x h x 3 / 2）。</returns>
    internal static byte[] RgbaToNv12(ReadOnlySpan<byte> bgra, int w, int h, int stride)
    {
        var nv12 = new byte[w * h + (w * h) / 2];
        int ySize = w * h;
        int uvW = w / 2, uvH = h / 2;

        for (int y = 0; y < h; y++)
        {
            int row = y * stride;
            for (int x = 0; x < w; x++)
            {
                int o = row + x * 4;
                int b = bgra[o], g = bgra[o + 1], r = bgra[o + 2];
                nv12[y * w + x] = (byte)Clamp(((66 * r + 129 * g + 25 * b + 128) >> 8) + 16);
            }
        }

        for (int y = 0; y < uvH; y++)
        {
            for (int x = 0; x < uvW; x++)
            {
                int r = 0, g = 0, b = 0;
                for (int dy = 0; dy < 2; dy++)
                {
                    int row = (y * 2 + dy) * stride;
                    for (int dx = 0; dx < 2; dx++)
                    {
                        int o = row + (x * 2 + dx) * 4;
                        b += bgra[o]; g += bgra[o + 1]; r += bgra[o + 2];
                    }
                }
                r >>= 2; g >>= 2; b >>= 2;
                int u = ((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128;
                int v = ((112 * r - 94 * g - 18 * b + 128) >> 8) + 128;
                int uvIndex = ySize + y * w + x * 2;
                nv12[uvIndex] = (byte)Clamp(u);
                nv12[uvIndex + 1] = (byte)Clamp(v);
            }
        }

        return nv12;
    }

    /// <summary>
    /// 纯 Y 平面 -> 灰度 RGBA（完全绕开色度）。
    /// 用途：把「亮度」与「色度」的责任切开——若灰度图干净而彩色图脏，责任 100% 在色度平面/上采样。
    /// </summary>
    internal static void YPlaneToRgba(ReadOnlySpan<byte> nv12, int w, int h, Span<byte> rgba)
    {
        for (int i = 0; i < w * h; i++)
        {
            byte v = nv12[i];
            int o = i * 4;
            rgba[o] = v; rgba[o + 1] = v; rgba[o + 2] = v; rgba[o + 3] = 255;
        }
    }

    /// <summary>
    /// 按 1:1 原始分辨率落盘若干帧（<b>不做任何缩放</b>），每帧输出彩色 + 纯 Y 灰度两张。
    /// </summary>
    /// <remarks>
    /// 存在意义：contact_sheet 每格仅 320 宽（1906 到 320 = 5.96x 缩小），
    /// 在其上判断"有无污染物"等于在重采样产物上找证据。定位画质问题必须看原始像素。
    /// </remarks>
    internal static List<string> DumpFullFrames(
        List<(byte[] Nv12, int W, int H, TimeSpan Ts)> frames, string dir, int count)
    {
        Directory.CreateDirectory(dir);
        var written = new List<string>();
        int n = Math.Min(count, frames.Count);
        if (n <= 0) return written;

        int step = Math.Max(1, frames.Count / n);
        var throwaway = new LumaStats();
        for (int i = 0; i < n; i++)
        {
            var f = frames[Math.Min(i * step, frames.Count - 1)];
            int w = f.W, h = f.H;

            var rgba = new byte[w * h * 4];
            Nv12ToRgba(f.Nv12, w, h, rgba, throwaway);
            string p1 = Path.Combine(dir, $"full_{i:D2}_{f.Ts.TotalSeconds:F2}s_color.png");
            Png.EncodeRgba(p1, w, h, rgba);
            written.Add(p1);

            var gray = new byte[w * h * 4];
            YPlaneToRgba(f.Nv12, w, h, gray);
            string p2 = Path.Combine(dir, $"full_{i:D2}_{f.Ts.TotalSeconds:F2}s_yplane.png");
            Png.EncodeRgba(p2, w, h, gray);
            written.Add(p2);
        }
        return written;
    }

    /// <summary>
    /// 方向性高频能量：分别统计<b>水平</b>与<b>垂直</b>相邻像素的平均绝对差，
    /// 外加<b>奇偶列/奇偶行</b>均值差（抓 1 像素周期的交替条纹）。
    /// </summary>
    /// <remarks>
    /// 判据（眼睛无关）：
    /// <list type="bullet">
    /// <item>自然图像水平/垂直高频大致相当，H/V 比通常落在 0.7~1.4。</item>
    /// <item><b>H/V &gt; 1.6 则 竖条纹</b>（水平方向异常高频）。</item>
    /// <item><b>H/V &lt; 0.6 则 横条纹</b>（典型隔行/梳状）。</item>
    /// <item>奇偶列差 &gt; 2.0 则 存在 1 像素周期竖向交替（色度上采样/半像素错位的经典特征）。</item>
    /// </list>
    /// </remarks>
    internal static string AnalyzePlane(ReadOnlySpan<byte> plane, int w, int h, string name)
    {
        long hSum = 0, hCnt = 0, vSum = 0, vCnt = 0;
        long evenColSum = 0, oddColSum = 0, evenColCnt = 0, oddColCnt = 0;
        long evenRowSum = 0, oddRowSum = 0, evenRowCnt = 0, oddRowCnt = 0;

        for (int y = 0; y < h; y++)
        {
            int rowBase = y * w;
            for (int x = 0; x < w; x++)
            {
                int v = plane[rowBase + x];
                if ((x & 1) == 0) { evenColSum += v; evenColCnt++; } else { oddColSum += v; oddColCnt++; }
                if ((y & 1) == 0) { evenRowSum += v; evenRowCnt++; } else { oddRowSum += v; oddRowCnt++; }

                if (x + 1 < w) { hSum += Math.Abs(plane[rowBase + x + 1] - v); hCnt++; }
                if (y + 1 < h) { vSum += Math.Abs(plane[rowBase + w + x] - v); vCnt++; }
            }
        }

        double hf = hCnt > 0 ? (double)hSum / hCnt : 0;
        double vf = vCnt > 0 ? (double)vSum / vCnt : 0;
        double ratio = vf > 0.0001 ? hf / vf : 0;
        double colDiff = Math.Abs((evenColCnt > 0 ? (double)evenColSum / evenColCnt : 0) -
                                  (oddColCnt > 0 ? (double)oddColSum / oddColCnt : 0));
        double rowDiff = Math.Abs((evenRowCnt > 0 ? (double)evenRowSum / evenRowCnt : 0) -
                                  (oddRowCnt > 0 ? (double)oddRowSum / oddRowCnt : 0));

        string verdict = ratio > 1.6 ? "竖条纹（水平高频异常）"
                       : ratio < 0.6 ? "横条纹/隔行（垂直高频异常）"
                       : "方向性正常";
        if (colDiff > 2.0) verdict += $" + 1px竖向交替(奇偶列差={colDiff:F2})";
        if (rowDiff > 2.0) verdict += $" + 1px横向交替(奇偶行差={rowDiff:F2})";

        return $"[FREQ-{name}] {w}x{h} | 水平高频={hf:F3} 垂直高频={vf:F3} H/V={ratio:F3} | " +
               $"奇偶列差={colDiff:F2} 奇偶行差={rowDiff:F2} => {verdict}";
    }

    private static int Clamp(int v) => v < 0 ? 0 : v > 255 ? 255 : v;

    /// <summary>面积平均(box)下采样：消除最近邻在大比例缩小时产生的混叠"雪花"。</summary>
    internal static byte[] ScaleRgbaBox(ReadOnlySpan<byte> src, int sw, int sh, int dw, int dh)
    {
        var dst = new byte[dw * dh * 4];
        for (int y = 0; y < dh; y++)
        {
            int sy0 = y * sh / dh;
            int sy1 = Math.Min(sh, Math.Max(sy0 + 1, (y + 1) * sh / dh));
            for (int x = 0; x < dw; x++)
            {
                int sx0 = x * sw / dw;
                int sx1 = Math.Min(sw, Math.Max(sx0 + 1, (x + 1) * sw / dw));
                long sr = 0, sg = 0, sb = 0;
                int cnt = 0;
                for (int sy = sy0; sy < sy1; sy++)
                    for (int sx = sx0; sx < sx1; sx++)
                    {
                        int si = (sy * sw + sx) * 4;
                        sr += src[si]; sg += src[si + 1]; sb += src[si + 2];
                        cnt++;
                    }
                if (cnt == 0) cnt = 1;
                int di = (y * dw + x) * 4;
                dst[di] = (byte)(sr / cnt);
                dst[di + 1] = (byte)(sg / cnt);
                dst[di + 2] = (byte)(sb / cnt);
                dst[di + 3] = 255;
            }
        }
        return dst;
    }

    internal static void Blit(byte[] cell, int cw, int ch, byte[] sheet, int sw, int sh, int ox, int oy)
    {
        for (int y = 0; y < ch; y++)
        {
            int dy = oy + y;
            if (dy < 0 || dy >= sh) continue;
            for (int x = 0; x < cw; x++)
            {
                int dx = ox + x;
                if (dx < 0 || dx >= sw) continue;
                int si = (y * cw + x) * 4;
                int di = (dy * sw + dx) * 4;
                sheet[di] = cell[si]; sheet[di + 1] = cell[si + 1];
                sheet[di + 2] = cell[si + 2]; sheet[di + 3] = 255;
            }
        }
    }
}
