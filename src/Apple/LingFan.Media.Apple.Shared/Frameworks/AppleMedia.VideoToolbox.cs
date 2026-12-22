using System.Runtime.InteropServices;

namespace LingFan.Media.Apple.Shared;

/// <summary>
/// AppleRuntime 的 VideoToolbox（硬解会话/解码标志/回调记录） 绑定分部。全量绑定约定（库名重定向/ABI/所有权）见 AppleMedia.cs 类头。
/// </summary>
public static unsafe partial class AppleRuntime
{
    /// <summary>VideoToolbox 解码输出回调记录：函数指针 + refcon（各 8 字节）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct VTDecompressionOutputCallbackRecord
    {
        /// <summary>VTDecompressionOutputCallback 函数指针（同 nint）。</summary>
        public nint decompressionOutputCallback;
        /// <summary>回调用户数据（void*）。</summary>
        public nint decompressionOutputRefCon;
    }

    /// <summary>VTDecompressionSessionDecodeFrame 标志：允许异步解压（回调可在会话内部线程、DecodeFrame 返回后触发）。</summary>
    /// <remarks>官方头文件值为 1&lt;&lt;0；该位清除时回调保证在 DecodeFrame 返回前触发，置位时回调可延后，
    /// 排空须调 <see cref="VTDecompressionSessionWaitForAsynchronousFrames"/>。</remarks>
    public const uint kVTDecodeFrame_EnableAsynchronousDecompression = 0x00000001u;
    /// <summary>VTDecompressionSessionDecodeFrame 标志：解码但不输出该帧（DPB/参考管理照常，回调收到空 imageBuffer）。</summary>
    public const uint kVTDecodeFrame_DoNotOutputFrame = 0x00000010u;
    /// <summary>解码输出回调 infoFlags：该帧被解码器丢弃，此时回调的 imageBuffer 为空属预期。</summary>
    public const uint kVTDecodeInfo_FrameDropped = 0x00000002u;

    /// <summary>VideoToolbox：<c>VTDecompressionSessionCreate</c>——创建硬解会话（+1；outputCallback 指向回调记录，生命周期须覆盖会话）。</summary>
    [LibraryImport("VideoToolbox", EntryPoint = "VTDecompressionSessionCreate")]
    public static partial int VTDecompressionSessionCreate(
        nint allocator, nint videoFormatDescription, nint videoDecoderSpecification,
        nint destinationImageBufferAttributes, nint outputCallback, out nint decompressionSessionOut);

    /// <summary>VideoToolbox：<c>VTDecompressionSessionDecodeFrame</c>——送入一帧压缩样本（异步标志下输出经回调返回）。</summary>
    [LibraryImport("VideoToolbox", EntryPoint = "VTDecompressionSessionDecodeFrame")]
    public static partial int VTDecompressionSessionDecodeFrame(
        nint session, nint sampleBuffer, uint decodeFlags, nint sourceFrameRefCon, nint infoFlagsOut);

    /// <summary>VideoToolbox：<c>VTDecompressionSessionWaitForAsynchronousFrames</c>——阻塞等待全部异步帧回调完成（排空/Flush 用）。</summary>
    [LibraryImport("VideoToolbox", EntryPoint = "VTDecompressionSessionWaitForAsynchronousFrames")]
    public static partial int VTDecompressionSessionWaitForAsynchronousFrames(nint session);

    /// <summary>VideoToolbox：<c>VTDecompressionSessionCompleteFrames</c>——要求会话完成截至指定呈现时间的待定帧并触发回调。</summary>
    /// <param name="session">VTDecompressionSessionRef。</param>
    /// <param name="completeUntilPresentationTimeStamp">完成到该呈现时间戳；传 <see cref="CMTime.Invalid"/>（kCMTimeInvalid）强制交出全部待定帧。</param>
    /// <returns>OSStatus（0=成功）。</returns>
    [LibraryImport("VideoToolbox", EntryPoint = "VTDecompressionSessionCompleteFrames")]
    public static partial int VTDecompressionSessionCompleteFrames(
        nint session, CMTime completeUntilPresentationTimeStamp);

    /// <summary>VideoToolbox：<c>VTDecompressionSessionInvalidate</c>——使会话失效（停止回调；随后仍须 CFRelease 平衡创建引用）。</summary>
    [LibraryImport("VideoToolbox", EntryPoint = "VTDecompressionSessionInvalidate")]
    public static partial void VTDecompressionSessionInvalidate(nint session);

    /// <summary>VideoToolbox：<c>VTSessionCopyProperty</c>——读取会话属性（返回值 +1 自有，调用方 CFRelease）。</summary>
    [LibraryImport("VideoToolbox", EntryPoint = "VTSessionCopyProperty")]
    public static partial int VTSessionCopyProperty(nint session, nint propertyKey, nint allocator, out nint propertyValueOut);
}
