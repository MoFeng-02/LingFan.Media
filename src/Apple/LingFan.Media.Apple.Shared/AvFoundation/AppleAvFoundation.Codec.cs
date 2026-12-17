using System.Runtime.InteropServices;

namespace LingFan.Media.Apple.Shared;

// AppleAvFoundation 的 编解码信息段（ListAudioCodecs/FourCc/核心媒体字符串常量/GetTrackCodecSubType/GetFirstTrackFormatDescription/IsNotSyncSample），部分类，由 AppleAvFoundation.cs 按职责拆分，编译期等价。
public static unsafe partial class AppleAvFoundation
{
    /// <summary>
    /// 枚举系统音频编解码器组件（AudioComponentFindNext 'adec'/'aenc'），返回 FourCC 清单（诊断用）。
    /// VM 环境可能缺 AAC 解码组件——'fmt?' 失败时据此区分参数错与组件缺。
    /// </summary>
    /// <returns>形如 "adec:[aac ,alac,...] aenc:[...]" 的清单；查询失败返回错误说明。</returns>
    public static string ListAudioCodecs()
    {
        try
        {
            var sb = new System.Text.StringBuilder();
            foreach (string type in new[] { "adec", "aenc" })
            {
                sb.Append(type).Append(":[");
                var desc = new AppleRuntime.AudioComponentDescription
                {
                    componentType = FourCc(type),
                };
                nint comp = nint.Zero;
                int guard = 0;
                while (guard++ < 256)
                {
                    comp = AppleRuntime.AudioComponentFindNext(comp, in desc);
                    if (comp == nint.Zero) break;
                    if (AppleRuntime.AudioComponentGetDescription(comp, out var d) == 0)
                        sb.Append(FourCcString(d.componentSubType)).Append(',');
                }
                sb.Append("] ");
            }
            return sb.ToString();
        }
        catch (Exception ex)
        {
            return $"枚举失败: {ex.GetType().Name}";
        }
    }

    private static uint FourCc(string s)
        => ((uint)s[0] << 24) | ((uint)s[1] << 16) | ((uint)s[2] << 8) | s[3];

    private static string FourCcString(uint v)
    {
        Span<char> c = stackalloc char[4];
        c[0] = (char)(v >> 24); c[1] = (char)(v >> 16); c[2] = (char)(v >> 8); c[3] = (char)v;
        return new string(c);
    }

    /// <summary>extern CFString 常量取实际 CFStringRef（二级指针，须 <see cref="Marshal.ReadIntPtr(nint)"/> 解引用）。</summary>
    private static nint GetCoreMediaStringConstant(string symbol)
    {
        nint addr = AppleRuntime.GetGlobalSymbol("CoreMedia", symbol);
        return addr == nint.Zero ? nint.Zero : Marshal.ReadIntPtr(addr);
    }

    /// <summary>取得轨道的编解码器子类型 FourCharCode（如 'avc1' / 'hvc1' / 'aac '），用于映射 <c>VideoCodec</c> / <c>AudioCodec</c>。</summary>
    public static uint GetTrackCodecSubType(nint track)
    {
        nint fmtDesc = GetFirstTrackFormatDescription(track);
        if (fmtDesc == nint.Zero) return 0;
        uint sub = AppleRuntime.CMFormatDescriptionGetMediaSubType(fmtDesc);
        AppleRuntime.CFRelease(fmtDesc); // GetFirstTrackFormatDescription 返回 +1
        return sub;
    }

    /// <summary>取得轨道首个格式描述（[track formatDescriptions] 首元素），返回 +1（CFRetain）。</summary>
    public static nint GetFirstTrackFormatDescription(nint track)
    {
        nint pool = AppleRuntime.objc_autoreleasePoolPush();
        try
        {
            nint arr = AppleRuntime.objc_msgSend(track, AppleRuntime.Sel("formatDescriptions"));
            if (arr == nint.Zero) return nint.Zero;
            nint retainedArr = AppleRuntime.CFRetain(arr);
            try
            {
                nint count = AppleRuntime.CFArrayGetCount(retainedArr);
                if (count == nint.Zero) return nint.Zero;
                nint desc = AppleRuntime.CFArrayGetValueAtIndex(retainedArr, nint.Zero);
                return desc == nint.Zero ? nint.Zero : AppleRuntime.CFRetain(desc);
            }
            finally
            {
                AppleRuntime.CFRelease(retainedArr);
            }
        }
        finally
        {
            AppleRuntime.objc_autoreleasePoolPop(pool);
        }
    }

    /// <summary>
    /// 判定压缩样本是否非同步帧（非关键帧）。
    /// 路径：CMSampleBufferGetSampleAttachmentsArray(sbuf, 0) -> 首 CFDictionary ->
    /// kCMSampleAttachmentKey_NotSync 的 CFBoolean 值（键缺失或值为 false 均为同步帧，官方口径）。
    /// 无附件数组时保守返回 <see langword="true"/>（视为非关键帧）。
    /// </summary>
    public static bool IsNotSyncSample(nint sampleBuffer)
    {
        nint attachments = AppleRuntime.CMSampleBufferGetSampleAttachmentsArray(sampleBuffer, 0);
        if (attachments == nint.Zero) return true;
        nint count = AppleRuntime.CFArrayGetCount(attachments);
        if (count == nint.Zero) return true;

        nint dict = AppleRuntime.CFArrayGetValueAtIndex(attachments, nint.Zero);
        if (dict == nint.Zero) return true;

        nint notSyncKey = GetCoreMediaStringConstant("kCMSampleAttachmentKey_NotSync");
        if (notSyncKey == nint.Zero) return true;

        // NotSync 是 CFBoolean：键存在但值为 false 同样表示同步帧，只查键存在会误判。
        nint value = AppleRuntime.CFDictionaryGetValue(dict, notSyncKey);
        return value != nint.Zero && AppleRuntime.CFBooleanGetValue(value) != 0;
    }
}
