using System.Runtime.InteropServices;

namespace LingFan.Media.Apple.Shared;

/// <summary>
/// Apple 原生媒体框架（CoreMedia / CoreVideo / VideoToolbox / AudioToolbox / CoreFoundation）C API 绑定层，
/// 与 <see cref="AppleRuntime"/> 同属全仓唯一 Apple 绑定源。全部 <c>[LibraryImport]</c> 静态解析，NativeAOT 零 IL2xxx。
/// </summary>
/// <remarks>
/// <para>所有 Core* 框架符号经中性库名（CoreMedia / CoreVideo / VideoToolbox / AudioToolbox / CoreFoundation）由
/// <see cref="AppleRuntime.ResolveAppleFramework"/> 重定向到 Apple framework 全路径；非 Apple 运行时返回 <see cref="nint.Zero"/>，fail-fast。</para>
/// <para>ABI 注意：返回 <c>CMTime</c>（24 字节结构）的 C 函数由本层以 <c>CMTime</c> 值返回声明——.NET marshaller 自动处理
/// sret（隐藏指针）约定。经 <c>objc_msgSend</c> 返回的 <c>CMTime</c>（如 <c>[asset duration]</c>）则改用
/// <see cref="AppleRuntime.objc_msgSend_CMTime"/>（结果指针作为末参，Apple arm64 stret 约定），避免结构按值返回的 ABI 歧义。</para>
/// <para>返回值约定：返回 <c>int</c> 的函数均为 OSStatus（<see cref="noErr"/>=0 成功）；返回 <c>nint</c> 的
/// CF/VT 对象引用按 Cocoa 命名规则持有所有权——Create/Copy 返回 +1（调用方负责 CFRelease），Get 返回借入引用（不得释放）。</para>
/// <para>各框架绑定按职责拆在同名分部文件：AppleMedia.CoreFoundation.cs / AppleMedia.CoreMedia.cs /
/// AppleMedia.CoreVideo.cs / AppleMedia.VideoToolbox.cs / AppleMedia.AudioToolbox.cs（全仓唯一 Apple 绑定源不变）。</para>
/// </remarks>
public static unsafe partial class AppleRuntime
{
    /// <summary>CoreMedia 有理数时间（value/timescale = 秒）。</summary>
    /// <remarks>[StructLayout(Sequential)]：value(int64) + timescale(int32) + flags(uint32) + epoch(int64) = 24 字节。</remarks>
    [StructLayout(LayoutKind.Sequential)]
    public struct CMTime
    {
        /// <summary>分子（与 <see cref="timescale"/> 相除得秒）。</summary>
        public long value;
        /// <summary>分母（每秒刻度数；0 表示无效/未定义时间基）。</summary>
        public int timescale;
        /// <summary>kCMTimeFlags 位标志（Valid=1 等）。</summary>
        public uint flags;
        /// <summary>时间纪元（通常为 0）。</summary>
        public long epoch;

        /// <summary>转换为秒（timescale 为 0 时返回 0，避免除零）。</summary>
        public readonly double ToSeconds() => timescale == 0 ? 0d : (double)value / timescale;

        /// <summary>由 .NET <see cref="TimeSpan"/>（100ns tick）构造 CMTime（timescale = 1e7 精确无损）。</summary>
        public static CMTime FromTicks(long ticks)
            => new() { value = ticks, timescale = 10_000_000, flags = 1u /*kCMTimeFlags_Valid*/, epoch = 0 };

        /// <summary>无效时间（kCMTimeInvalid），用作 decode/display 时间戳占位。</summary>
        public static CMTime Invalid()
            => new() { value = 0, timescale = 0, flags = 0x17u /*Valid|ImpliedValue|Indefinite*/, epoch = 0 };
    }

    /// <summary>单个样本的时间信息：3 x CMTime = 72 字节（duration / presentationTimeStamp / decodeTimeStamp）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct CMSampleTimingInfo
    {
        /// <summary>样本时长（无效时间表示未知）。</summary>
        public CMTime duration;
        /// <summary>呈现时间戳（PTS）。</summary>
        public CMTime presentationTimeStamp;
        /// <summary>解码时间戳（DTS；无 B 帧重排时为无效时间）。</summary>
        public CMTime decodeTimeStamp;
    }

    /// <summary>时间区间：2 x CMTime = 48 字节（start + duration）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct CMTimeRange
    {
        /// <summary>区间起点。</summary>
        public CMTime Start;
        /// <summary>区间时长。</summary>
        public CMTime Duration;
    }

    /// <summary>CoreMedia：<c>CMTimeRangeMake</c>——由起点与时长构造时间区间（24 字节以上结构经隐藏指针返回）。</summary>
    [LibraryImport("CoreMedia", EntryPoint = "CMTimeRangeMake")]
    public static partial void CMTimeRangeMake(out CMTimeRange result, CMTime start, CMTime duration);

    private static CMTime? _kCMTimePositiveInfinity;
    /// <summary>解析 <c>kCMTimePositiveInfinity</c> 全局常量（extern const CMTime，符号即结构体地址）。</summary>
    public static CMTime CMTimePositiveInfinity
    {
        get
        {
            if (_kCMTimePositiveInfinity.HasValue) return _kCMTimePositiveInfinity.Value;
            nint sym = GetGlobalSymbol("CoreMedia", "kCMTimePositiveInfinity");
            var v = sym == nint.Zero ? default : Marshal.PtrToStructure<CMTime>(sym);
            _kCMTimePositiveInfinity = v;
            return v;
        }
    }

    /// <summary>CoreGraphics 尺寸：16 字节，2 x double（ARM64 属 HFA，x86_64 走 SSE 寄存器）。</summary>
    /// <remarks>必须以"返回结构"方式声明——绝不可用隐藏指针 sret（CGSize 走寄存器返回，非内存返回）。</remarks>
    [StructLayout(LayoutKind.Sequential)]
    public struct CGSize
    {
        /// <summary>宽度（点）。</summary>
        public double width;
        /// <summary>高度（点）。</summary>
        public double height;
    }

    /// <summary>经 objc_msgSend 取得 CGSize 按值返回的属性（寄存器返回，非 sret）。</summary>
    [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
    public static partial CGSize objc_msgSend_CGSize(nint receiver, nint selector);

    /// <summary>OSStatus 成功码（0）。</summary>
    public const int noErr = 0;
}


/// <summary>
/// <see cref="AppleRuntime"/> 的 Objective-C 扩展重载（与 <see cref="AppleRuntime"/> 同文件分类，集中放置 CMTime 按值返回的 objc 变体）。
/// </summary>
public static unsafe partial class AppleRuntime
{
    /// <summary>
    /// 经 objc_msgSend 取得 CMTime 按值返回的属性（如 <c>[asset duration]</c>）。
    /// </summary>
    /// <remarks>
    /// <b>ABI 关键</b>：两种架构的取值约定不同。
    /// arm64 把结果指针作为<b>最后一个参数</b>经普通寄存器传递（objc_msgSend_stret 语义并入统一入口），
    /// 按标准 AAPCS64 的 x8 传址会导致结果指针错位。
    /// x86_64 对大于 16 字节的结构返回必须走 <c>objc_msgSend_stret</c>，结果指针是<b>第一个参数</b>；
    /// 普通 objc_msgSend 会按错位的寄存器解释返回值。按进程架构分派到对应入口。
    /// </remarks>
    /// <param name="receiver">objc 对象。</param>
    /// <param name="selector">选择器。</param>
    /// <param name="result">输出时间。</param>
    public static void objc_msgSend_CMTime(nint receiver, nint selector, out CMTime result)
    {
        if (RuntimeInformation.ProcessArchitecture == Architecture.X64)
            objc_msgSend_stret_CMTime(out result, receiver, selector);
        else
            objc_msgSend_arm64_CMTime(receiver, selector, out result);
    }

    /// <summary>x86_64：CMTime 经 objc_msgSend_stret 返回（结果指针首参）。</summary>
    [LibraryImport("libobjc", EntryPoint = "objc_msgSend_stret")]
    private static partial void objc_msgSend_stret_CMTime(out CMTime result, nint receiver, nint selector);

    /// <summary>arm64：CMTime 经 objc_msgSend 返回（结果指针末参）。</summary>
    [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
    private static partial void objc_msgSend_arm64_CMTime(nint receiver, nint selector, out CMTime result);

    /// <summary>经 objc_msgSend 取得 CMTimeRange 按值返回的属性（如 [track timeRange]，48 字节）。</summary>
    /// <param name="receiver">objc 对象。</param>
    /// <param name="selector">选择器。</param>
    /// <param name="result">输出时间区间。</param>
    public static void objc_msgSend_CMTimeRange(nint receiver, nint selector, out CMTimeRange result)
    {
        if (RuntimeInformation.ProcessArchitecture == Architecture.X64)
            objc_msgSend_stret_CMTimeRange(out result, receiver, selector);
        else
            objc_msgSend_arm64_CMTimeRange(receiver, selector, out result);
    }

    /// <summary>x86_64：CMTimeRange 经 objc_msgSend_stret 返回（结果指针首参）。</summary>
    [LibraryImport("libobjc", EntryPoint = "objc_msgSend_stret")]
    private static partial void objc_msgSend_stret_CMTimeRange(out CMTimeRange result, nint receiver, nint selector);

    /// <summary>arm64：CMTimeRange 经 objc_msgSend 返回（结果指针末参）。</summary>
    [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
    private static partial void objc_msgSend_arm64_CMTimeRange(nint receiver, nint selector, out CMTimeRange result);

    /// <summary>setTimeRange: —— CMTimeRange（48 字节，按隐藏指针传参）经 <c>ref</c> 传递。</summary>
    [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
    public static partial nint objc_msgSend(nint receiver, nint selector, ref CMTimeRange range);

    /// <summary>带两个参数的 objc 选择器（如 <c>initWithAsset:error:</c>）：第 3 参为 id，第 4 参为 <c>NSError**</c>（按 <c>ref nint</c> 传递）。</summary>
    [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
    public static partial nint objc_msgSend(nint receiver, nint selector, nint arg1, ref nint arg2);

    /// <summary>NSString* -> C# 字符串（UTF8String 选择器返回 const char*，立即读取）。</summary>
    public static string? GetString(nint nsString)
    {
        if (nsString == nint.Zero) return null;
        nint cstr = objc_msgSend(nsString, Sel("UTF8String"));
        return cstr == nint.Zero ? null : Marshal.PtrToStringUTF8(cstr);
    }

    /// <summary>AVAssetReader 状态：未知（尚未开始）。</summary>
    public const int AVAssetReaderStatusUnknown = 0;
    /// <summary>AVAssetReader 状态：读取中。</summary>
    public const int AVAssetReaderStatusReading = 1;
    /// <summary>AVAssetReader 状态：读取完成（全部样本已产出）。</summary>
    public const int AVAssetReaderStatusCompleted = 2;
    /// <summary>AVAssetReader 状态：失败（错误经 NSError 取得）。</summary>
    public const int AVAssetReaderStatusFailed = 3;
    /// <summary>AVAssetReader 状态：已取消。</summary>
    public const int AVAssetReaderStatusCancelled = 4;
}
