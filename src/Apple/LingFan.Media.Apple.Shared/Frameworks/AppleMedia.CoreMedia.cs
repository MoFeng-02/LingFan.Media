using System.Runtime.InteropServices;

namespace LingFan.Media.Apple.Shared;

/// <summary>
/// AppleRuntime 的 CoreMedia（样本缓冲/格式描述/数据块/编解码器类型） 绑定分部。全量绑定约定（库名重定向/ABI/所有权）见 AppleMedia.cs 类头。
/// </summary>
public static unsafe partial class AppleRuntime
{
    /// <summary>VideoToolbox 编解码器类型：H.264/AVC（FourCharCode 'avc1'）。</summary>
    public const uint kCMVideoCodecType_H264 = 0x61766331u; // 'avc1'
    /// <summary>VideoToolbox 编解码器类型：H.265/HEVC（FourCharCode 'hvc1'）。</summary>
    public const uint kCMVideoCodecType_HEVC = 0x68766331u; // 'hvc1'
    /// <summary>CoreMedia：<c>CMSampleBufferGetDataBuffer</c>——取样本数据块（CMBlockBuffer，借入引用；无数据返回 0）。</summary>
    [LibraryImport("CoreMedia", EntryPoint = "CMSampleBufferGetDataBuffer")]
    public static partial nint CMSampleBufferGetDataBuffer(nint sbuf);

    /// <summary>CoreMedia：<c>CMSampleBufferGetFormatDescription</c>——取格式描述（CMFormatDescription，借入引用）。</summary>
    [LibraryImport("CoreMedia", EntryPoint = "CMSampleBufferGetFormatDescription")]
    public static partial nint CMSampleBufferGetFormatDescription(nint sbuf);

    /// <summary>CoreMedia：<c>CMSampleBufferGetPresentationTimeStamp</c>——取样本呈现时间戳（PTS）。返回 CMTime（24 字节）由 marshaller 经 sret 处理。</summary>
    [LibraryImport("CoreMedia", EntryPoint = "CMSampleBufferGetPresentationTimeStamp")]
    public static partial CMTime CMSampleBufferGetPresentationTimeStamp(nint sbuf);

    /// <summary>CoreMedia：<c>CMSampleBufferGetDuration</c>——取样本总时长（sret 返回 CMTime）。</summary>
    [LibraryImport("CoreMedia", EntryPoint = "CMSampleBufferGetDuration")]
    public static partial CMTime CMSampleBufferGetDuration(nint sbuf);

    /// <summary>CoreMedia：<c>CMSampleBufferGetNumSamples</c>——取样本个数（视频帧恒为 1）。</summary>
    [LibraryImport("CoreMedia", EntryPoint = "CMSampleBufferGetNumSamples")]
    public static partial nint CMSampleBufferGetNumSamples(nint sbuf);

    /// <summary>CoreMedia：<c>CMSampleBufferGetTotalSampleSize</c>——取全部样本数据总字节数。</summary>
    [LibraryImport("CoreMedia", EntryPoint = "CMSampleBufferGetTotalSampleSize")]
    public static partial nuint CMSampleBufferGetTotalSampleSize(nint sbuf);

    /// <summary>CoreMedia：<c>CMSampleBufferGetSampleAttachmentsArray</c>——取样本附件字典数组（借入引用；含同步/丢帧等标记）。</summary>
    [LibraryImport("CoreMedia", EntryPoint = "CMSampleBufferGetSampleAttachmentsArray")]
    public static partial nint CMSampleBufferGetSampleAttachmentsArray(nint sbuf, byte createIfNecessary);

    /// <summary>CoreMedia：<c>CMFormatDescriptionGetExtensions</c>——取格式描述全量扩展字典（借入 CFDictionaryRef）。</summary>
    /// <param name="formatDescription">CMFormatDescriptionRef。</param>
    /// <returns>扩展字典（借入，不得释放）；无则 Zero。</returns>
    [LibraryImport("CoreMedia", EntryPoint = "CMFormatDescriptionGetExtensions")]
    public static partial nint CMFormatDescriptionGetExtensions(nint formatDescription);

    /// <summary>CoreMedia：<c>CMFormatDescriptionGetExtension</c>——取格式描述扩展（如色彩元数据；借入引用）。</summary>
    [LibraryImport("CoreMedia", EntryPoint = "CMFormatDescriptionGetExtension")]
    public static partial int CMFormatDescriptionGetExtension(nint formatDescription, nint extensionKey, out nint outExtension);

    /// <summary>CoreMedia：<c>CMFormatDescriptionGetMediaSubType</c>——取媒体子类型 FourCharCode（编解码器标识）。</summary>
    [LibraryImport("CoreMedia", EntryPoint = "CMFormatDescriptionGetMediaSubType")]
    public static partial uint CMFormatDescriptionGetMediaSubType(nint formatDescription);

    /// <summary>CoreMedia：<c>CMAudioFormatDescriptionGetMagicCookie</c>——取音频格式描述的 magic cookie（AAC=AudioSpecificConfig，借入指针）。</summary>
    /// <param name="formatDescription">CMAudioFormatDescriptionRef。</param>
    /// <param name="cookieSizeOut">cookie 字节数（可空传 null 指针语义——本绑定以 out 传址）。</param>
    /// <returns>cookie 字节指针（借入，生命周期随格式描述）；无 cookie 返回 Zero。</returns>
    [LibraryImport("CoreMedia", EntryPoint = "CMAudioFormatDescriptionGetMagicCookie")]
    public static partial nint CMAudioFormatDescriptionGetMagicCookie(nint formatDescription, out nuint cookieSizeOut);

    /// <summary>CoreMedia：<c>CMAudioFormatDescriptionGetStreamBasicDescription</c>——取音频 ASBD（借入指针）。</summary>
    /// <param name="formatDescription">CMAudioFormatDescriptionRef。</param>
    /// <returns>AudioStreamBasicDescription*（借入）；无则 Zero。</returns>
    [LibraryImport("CoreMedia", EntryPoint = "CMAudioFormatDescriptionGetStreamBasicDescription")]
    public static partial nint CMAudioFormatDescriptionGetStreamBasicDescription(nint formatDescription);

    /// <summary>CoreMedia：<c>CMVideoFormatDescriptionGetH264ParameterSetAtIndex</c>——按下标取 H.264 参数集（SPS/PPS，借入指针）。</summary>
    /// <remarks>官方签名 6 参：末参 nalUnitHeaderLength（int*，可 NULL）。漏声明该参时
    /// 原生侧向未传参的寄存器垃圾地址写 4 字节 -> SIGBUS。可空出参以 out int 传址。</remarks>
    [LibraryImport("CoreMedia", EntryPoint = "CMVideoFormatDescriptionGetH264ParameterSetAtIndex")]
    public static partial int CMVideoFormatDescriptionGetH264ParameterSetAtIndex(
        nint formatDescription, nuint parameterSetIndex, out nint parameterSetPointer,
        out nuint parameterSetLength, out nint parameterSetCount, out int nalUnitHeaderLength);

    /// <summary>CoreMedia：<c>CMVideoFormatDescriptionGetHEVCParameterSetAtIndex</c>——按下标取 HEVC 参数集（VPS/SPS/PPS，借入指针）。</summary>
    /// <remarks>同 H264 版：末参 nalUnitHeaderLength 不可漏（见上）。</remarks>
    [LibraryImport("CoreMedia", EntryPoint = "CMVideoFormatDescriptionGetHEVCParameterSetAtIndex")]
    public static partial int CMVideoFormatDescriptionGetHEVCParameterSetAtIndex(
        nint formatDescription, nuint parameterSetIndex, out nint parameterSetPointer,
        out nuint parameterSetLength, out nint parameterSetCount, out int nalUnitHeaderLength);

    /// <summary>CoreMedia：<c>CMBlockBufferGetDataPointer</c>——取数据块指针（可能仅覆盖 offset 起的连续段，须对照 lengthAtOffset/totalLength）。</summary>
    [LibraryImport("CoreMedia", EntryPoint = "CMBlockBufferGetDataPointer")]
    public static partial int CMBlockBufferGetDataPointer(
        nint blockBuffer, nuint offset, out nuint lengthAtOffset, out nuint totalLength, out nint dataPointer);

    /// <summary>CoreMedia：<c>CMBlockBufferCopyDataBytes</c>——把数据块指定区间拷贝到调用方缓冲（非连续块的安全读取路径，+0 拷贝无所有权转移）。</summary>
    /// <param name="theSourceBuffer">源 CMBlockBufferRef。</param>
    /// <param name="offsetToData">源内起始偏移。</param>
    /// <param name="dataLength">拷贝字节数。</param>
    /// <param name="destination">目标缓冲指针（调用方保证容量 ≥ dataLength）。</param>
    /// <returns>OSStatus（0 = 成功）。</returns>
    [LibraryImport("CoreMedia", EntryPoint = "CMBlockBufferCopyDataBytes")]
    public static partial int CMBlockBufferCopyDataBytes(
        nint theSourceBuffer, nuint offsetToData, nuint dataLength, nint destination);

    /// <summary>CoreMedia：<c>CMBlockBufferCreateWithMemoryBlock</c>——以外部内存创建数据块（+1；memoryBlock 所有权由 flags/kCFAllocatorNull 约定）。</summary>
    [LibraryImport("CoreMedia", EntryPoint = "CMBlockBufferCreateWithMemoryBlock")]
    public static partial int CMBlockBufferCreateWithMemoryBlock(
        nint allocator, nint memoryBlock, nuint blockLength, nint blockAllocator,
        nint customBlockSource, nuint offsetToData, nuint dataLength, uint flags, out nint blockBufferOut);

    /// <summary>CoreMedia：<c>CMSampleBufferCreateReady</c>——由数据块/格式/时间信息创建就绪样本缓冲（+1）。</summary>
    [LibraryImport("CoreMedia", EntryPoint = "CMSampleBufferCreateReady")]
    public static partial int CMSampleBufferCreateReady(
        nint allocator, nint blockBuffer, nint formatDescription,
        nint numSamples, nint numSampleTimingEntries, nint sampleTimingArray,
        nint numSampleSizes, nint sampleSizeArray, out nint sbufOut);

    /// <summary>CoreMedia：<c>CMVideoFormatDescriptionCreateFromH264ParameterSets</c>——由 SPS/PPS 创建 H.264 格式描述（+1）。</summary>
    [LibraryImport("CoreMedia", EntryPoint = "CMVideoFormatDescriptionCreateFromH264ParameterSets")]
    public static partial int CMVideoFormatDescriptionCreateFromH264ParameterSets(
        nint allocator, nuint parameterSetCount, nint parameterSetPointers, nint parameterSetSizes,
        int nalUnitHeaderLength, out nint formatDescriptionOut);

    /// <summary>CoreMedia：<c>CMVideoFormatDescriptionCreateFromHEVCParameterSets</c>——由 VPS/SPS/PPS 创建 HEVC 格式描述（+1）。</summary>
    [LibraryImport("CoreMedia", EntryPoint = "CMVideoFormatDescriptionCreateFromHEVCParameterSets")]
    public static partial int CMVideoFormatDescriptionCreateFromHEVCParameterSets(
        nint allocator, nuint parameterSetCount, nint parameterSetPointers, nint parameterSetSizes,
        int nalUnitHeaderLength, nint extensions, out nint formatDescriptionOut);
}
