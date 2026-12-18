using System.Runtime.InteropServices;
using System.Text;

namespace LingFan.Media.OpenHarmonyDecodeProbe;

/// <summary>
/// 解码器能力查询导出：回答「当前设备有没有硬解」。
/// 两条通道：按硬件/软件类别查询单个 MIME（与后端同一 NDK 接口）；
/// 按编解码器类型全量枚举（OH_AVCodec_GetCapabilityList，API 24+）。
/// 探针自带绑定，不依赖后端 internal 类型。
/// </summary>
public static unsafe partial class ProbeCaps
{
    private const string CodecBase = "libnative_media_codecbase.so";

    [LibraryImport(CodecBase, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint OH_AVCodec_GetCapability(string mime,
        [MarshalAs(UnmanagedType.U1)] bool isEncoder);

    [LibraryImport(CodecBase, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint OH_AVCodec_GetCapabilityByCategory(string mime,
        [MarshalAs(UnmanagedType.U1)] bool isEncoder, int category);

    [LibraryImport(CodecBase)]
    private static partial nint OH_AVCodec_GetCapabilityList(int codecType, uint* count);

    [LibraryImport(CodecBase)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool OH_AVCapability_IsHardware(nint capability);

    [LibraryImport(CodecBase)]
    private static partial nint OH_AVCapability_GetName(nint capability);

    [LibraryImport(CodecBase)]
    private static partial nint OH_AVCapability_GetMimeType(nint capability);

    private static byte[] s_nameBuf = new byte[256];
    private static readonly GCHandle s_namePin = GCHandle.Alloc(s_nameBuf, GCHandleType.Pinned);

    /// <summary>查询指定 MIME 的解码器组件。</summary>
    /// <param name="mimePtr">MIME（UTF-8）。</param>
    /// <param name="category">0=硬件 1=软件（OH_AVCodecCategory）。</param>
    /// <returns>1=命中且 IsHardware 为真；0=命中但非硬件；-1=无匹配；-2=异常。</returns>
    [UnmanagedCallersOnly(EntryPoint = "probe_caps")]
    public static int Caps(nint mimePtr, int category)
    {
        try
        {
            string? mime = Marshal.PtrToStringUTF8(mimePtr);
            if (string.IsNullOrEmpty(mime)) return -2;
            nint cap = OH_AVCodec_GetCapabilityByCategory(mime!, false, category);
            if (cap == nint.Zero) return -1;
            nint namePtr = OH_AVCapability_GetName(cap);
            string name = namePtr != nint.Zero ? (Marshal.PtrToStringUTF8(namePtr) ?? "") : "";
            byte[] bytes = Encoding.UTF8.GetBytes(name);
            int n = Math.Min(bytes.Length, s_nameBuf.Length - 1);
            Array.Copy(bytes, s_nameBuf, n);
            s_nameBuf[n] = 0;
            return OH_AVCapability_IsHardware(cap) ? 1 : 0;
        }
        catch (Exception)
        {
            return -2;
        }
    }

    /// <summary>取最近一次能力查询的组件名（UTF-8 静态缓冲）。</summary>
    /// <returns>组件名指针。</returns>
    [UnmanagedCallersOnly(EntryPoint = "probe_caps_name")]
    public static nint CapsName() => s_namePin.AddrOfPinnedObject();

    /// <summary>
    /// 全量枚举设备上的编解码器能力并写入 dir/caps-report.txt。
    /// 枚举四类编解码器（视频编码/视频解码/音频编码/音频解码），逐项记录组件名、
    /// 硬件标志与 MIME；另记录关键 MIME 的推荐组件与按类别查询结果。
    /// </summary>
    /// <param name="dirPtr">输出目录（UTF-8；NAPI 壳传入沙箱 files 目录）。</param>
    /// <returns>0=已写出报告；-1=写文件失败；-2=异常。</returns>
    [UnmanagedCallersOnly(EntryPoint = "probe_caps_dump")]
    public static int CapsDump(nint dirPtr)
    {
        try
        {
            string? dir = Marshal.PtrToStringUTF8(dirPtr);
            if (string.IsNullOrEmpty(dir)) return -1;
            var sb = new StringBuilder();
            sb.AppendLine("=== OpenHarmony codec capability dump ===");
            sb.AppendLine($"time={DateTime.Now:yyyy-MM-dd HH:mm:ss}");

            string[] typeNames = ["VIDEO_ENCODER", "VIDEO_DECODER", "AUDIO_ENCODER", "AUDIO_DECODER"];
            for (int type = 0; type < typeNames.Length; type++)
            {
                uint count = 0;
                nint list;
                try
                {
                    list = OH_AVCodec_GetCapabilityList(type, &count);
                }
                catch (Exception ex)
                {
                    sb.AppendLine($"--- type={typeNames[type]}({type}) GetCapabilityList 异常: {ex.GetType().Name}: {ex.Message}");
                    continue;
                }
                sb.AppendLine($"--- type={typeNames[type]}({type}) count={count} list=0x{list:X} ---");
                if (list == nint.Zero) continue;
                for (uint i = 0; i < count; i++)
                {
                    nint cap = Marshal.ReadIntPtr(list, (int)i * IntPtr.Size);
                    if (cap == nint.Zero)
                    {
                        sb.AppendLine($"  [{i}] NULL");
                        continue;
                    }
                    sb.AppendLine($"  [{i}] {Describe(cap)}");
                }
            }

            string[] mimes = ["video/avc", "video/hevc", "video/vp8", "video/vp9", "video/av01", "audio/mp4a-latm", "audio/opus"];
            sb.AppendLine("--- per-mime lookups (decoder) ---");
            foreach (string mime in mimes)
            {
                sb.AppendLine($"mime={mime}");
                sb.AppendLine($"  recommended: {DescribeSafe(() => OH_AVCodec_GetCapability(mime, false))}");
                sb.AppendLine($"  category=HARDWARE: {DescribeSafe(() => OH_AVCodec_GetCapabilityByCategory(mime, false, 0))}");
                sb.AppendLine($"  category=SOFTWARE: {DescribeSafe(() => OH_AVCodec_GetCapabilityByCategory(mime, false, 1))}");
            }

            string text = sb.ToString();
            Console.WriteLine(text);
            File.WriteAllText(Path.Combine(dir, "caps-report.txt"), text);
            return 0;
        }
        catch (Exception)
        {
            return -2;
        }
    }

    private static string Describe(nint cap)
    {
        if (cap == nint.Zero) return "NULL";
        return $"hw={SafeHw(cap)} name={SafeName(cap)} mime={SafeMime(cap)}";
    }

    private static string SafeName(nint cap)
    {
        try
        {
            nint ptr = OH_AVCapability_GetName(cap);
            return ptr == nint.Zero ? "" : (Marshal.PtrToStringUTF8(ptr) ?? "");
        }
        catch (Exception ex)
        {
            return $"<{ex.GetType().Name}>";
        }
    }

    private static string SafeMime(nint cap)
    {
        try
        {
            nint ptr = OH_AVCapability_GetMimeType(cap);
            return ptr == nint.Zero ? "" : (Marshal.PtrToStringUTF8(ptr) ?? "");
        }
        catch (Exception ex)
        {
            return $"<{ex.GetType().Name}>";
        }
    }

    private static string SafeHw(nint cap)
    {
        try
        {
            return OH_AVCapability_IsHardware(cap) ? "true" : "false";
        }
        catch (Exception ex)
        {
            return $"<{ex.GetType().Name}>";
        }
    }

    private static string DescribeSafe(Func<nint> getPtr)
    {
        try
        {
            return Describe(getPtr());
        }
        catch (Exception ex)
        {
            return $"<{ex.GetType().Name}: {ex.Message}>";
        }
    }
}
