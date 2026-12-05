using System.Runtime.InteropServices;

namespace LingFan.Media.Apple.Shared;

/// <summary>
/// AVFoundation / Foundation 托管助手（建 AVAsset / AVAssetReader / NSArray / NSDictionary / NSString 等）。
/// 全部消费 <see cref="AppleRuntime.objc_msgSend(nint, nint)"/> 等固定签名重载，不引入第二处 Apple 绑定。
/// </summary>
/// <remarks>
/// <para>对象所有权遵循 Cocoa 规则：<c>alloc</c>/<c>init</c> 返回 +1（调用方须 <see cref="Release"/>）；
/// property getter / 工厂方法返回 autoreleased，跨 autorelease 池边界使用前须 <see cref="Retain"/>。</para>
/// <para>所有构造类方法（Create*）均在 autorelease 池内构建，池外仅返回 +1 自有对象，避免无池环境（NativeAOT）逐帧泄漏。</para>
/// </remarks>
public static unsafe partial class AppleAvFoundation
{
    /// <summary>NSString* -> 托管字符串。</summary>
    public static string? AsString(nint ns) => AppleRuntime.GetString(ns);

    /// <summary>Retain（Cocoa +1）。</summary>
    public static nint Retain(nint obj) => AppleRuntime.objc_retain(obj);

    /// <summary>Release（Cocoa -1）。</summary>
    public static void Release(nint obj) => AppleRuntime.objc_release(obj);
}
