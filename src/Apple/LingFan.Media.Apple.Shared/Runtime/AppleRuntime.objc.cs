using System.Runtime.InteropServices;

namespace LingFan.Media.Apple.Shared;

/// <summary>
/// objc_msgSend 多固定签名重载（AOT 源生成 marshaller 不支持变参，按参数个数/类型预声明固定签名）。
/// </summary>
public static unsafe partial class AppleRuntime
{
    // objc_msgSend 多固定签名重载（id 返回 = nint；标量 NSUInteger 用 nuint，id/指针用 nint）

    /// <summary>无参消息发送（getter / 工厂 / alloc / init / 命令缓冲 / drawable / commit 等）。</summary>
    [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
    public static partial nint objc_msgSend(nint receiver, nint selector);

    /// <summary>1 个 id 参数（setDevice: / setLayer: / setVertexFunction: / setFragmentFunction: / newFunctionWithName: / newTextureWithDescriptor: / presentDrawable: / renderCommandEncoderWithDescriptor: / setRenderPipelineState: / setTexture: 等）。</summary>
    [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
    public static partial nint objc_msgSend(nint receiver, nint selector, nint arg0);

    /// <summary>1 个 NSUInteger 参数（setPixelFormat: / setLoadAction: / setStoreAction: / objectAtIndexedSubscript: 等）。</summary>
    [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
    public static partial nint objc_msgSend(nint receiver, nint selector, nuint arg0);

    /// <summary>1 个 BOOL/char 参数（setOpaque: / setWantsLayer: / mipmapped: 等）。</summary>
    [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
    public static partial nint objc_msgSend(nint receiver, nint selector, byte arg0);

    /// <summary>CGSize 按值（setDrawableSize:，16 字节 HFA，两个 double）。</summary>
    [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
    public static partial nint objc_msgSend(nint receiver, nint selector, double a, double b);

    /// <summary>2 个 id 参数（initWithURL:options: / setObject:forKey: / initWithTrack:outputSettings: 等）。</summary>
    /// <remarks>
    /// <b>arm64 ABI 关键</b>：必须存在纯 (id,id) 签名重载。若调用落入 (nint,nint,double,double) HFA 重载，
    /// nint 会隐式转成 double，指针位模式被当作浮点送进 SIMD 寄存器，原生侧读到垃圾指针即 SIGSEGV。
    /// </remarks>
    [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
    public static partial nint objc_msgSend(nint receiver, nint selector, nint arg0, nint arg1);

    /// <summary>C 字符串参数（stringWithUTF8String:）。</summary>
    /// <param name="receiver">objc 对象（id）。</param>
    /// <param name="selector">objc 选择器（SEL）。</param>
    /// <param name="arg0">UTF-8 NUL 结尾字符串指针。</param>
    [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
    public static partial nint objc_msgSend(nint receiver, nint selector, byte* arg0);

    /// <summary>id + NSUInteger（setFragmentTexture:atIndex: 等）。</summary>
    [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
    public static partial nint objc_msgSend(nint receiver, nint selector, nint arg0, nuint arg1);

    /// <summary>id + 2xNSUInteger（setVertexBuffer:offset:atIndex: / setFragmentBytes:length:atIndex: / newBufferWithBytes:length:options: 等）。</summary>
    [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
    public static partial nint objc_msgSend(nint receiver, nint selector, nint arg0, nuint arg1, nuint arg2);

    /// <summary>id + id + NSUInteger（newTextureWithDescriptor:iosurface:plane: 等）。</summary>
    /// <param name="receiver">objc 对象（id）。</param>
    /// <param name="selector">objc 选择器（SEL）。</param>
    /// <param name="arg0">第一个 id 参数。</param>
    /// <param name="arg1">第二个指针/id 参数。</param>
    /// <param name="arg2">NSUInteger 参数。</param>
    [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
    public static partial nint objc_msgSend(nint receiver, nint selector, nint arg0, nint arg1, nuint arg2);

    /// <summary>3xNSUInteger + byte（texture2DDescriptorWithPixelFormat:width:height:mipmapped:，末参 BOOL）。</summary>
    [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
    public static partial nint objc_msgSend(nint receiver, nint selector, nuint arg0, nuint arg1, nuint arg2, byte arg3);

    /// <summary>id + 错误指针（newRenderPipelineStateWithDescriptor:error:，失败时经 arg1 返回 NSError）。</summary>
    [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
    public static partial nint objc_msgSend(nint receiver, nint selector, nint arg0, nint* arg1);

    /// <summary>id + id + 错误指针（newLibraryWithSource:options:error:，失败时经 arg2 返回 NSError）。</summary>
    [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
    public static partial nint objc_msgSend(nint receiver, nint selector, nint arg0, nint arg1, nint* arg2);

    /// <summary>3xNSUInteger（drawPrimitives:vertexStart:vertexCount:）。</summary>
    [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
    public static partial nint objc_msgSend(nint receiver, nint selector, nuint arg0, nuint arg1, nuint arg2);

    /// <summary>
    /// replaceRegion:mipmapLevel:withBytes:bytesPerRow:——MTLRegion（48 字节）按值传递 + 3xNSUInteger。
    /// </summary>
    /// <remarks>独立方法名（非 objc_msgSend 重载）：避免与 texture2DDescriptor 的 6 参数值重载（nuint,nuint,nuint,byte）
    /// 在重载解析时因 nint/nuint/byte 互隐式转换而产生歧义。EntryPoint 仍为原生 objc_msgSend。</remarks>
    [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
    public static partial nint objc_msgSendReplaceRegion(nint receiver, nint selector, MTLRegion region, nuint level, nint bytes, nuint bytesPerRow);

    /// <summary>MTLClearColor（32 字节）按值传递（setClearColor:）。</summary>
    [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
    public static partial nint objc_msgSend(nint receiver, nint selector, MTLClearColor clearColor);

    /// <summary>
    /// copyFromTexture:sourceSlice:sourceLevel:sourceOrigin:sourceSize:toTexture:destinationSlice:destinationLevel:destinationOrigin:
    /// ——blit 拷贝。MTLOrigin（24 字节）与 MTLSize（24 字节）在小端 x86_64 上经栈按值传递；arm64 上前两个结构可经寄存器。
    /// </summary>
    /// <remarks>
    /// 结构参数必须<b>按值</b>声明（Origin/Size 值传）：x86_64 的 Apple 变体 objc_msgSend 会按寄存器负载自适应切换
    /// 到 objc_msgSend_stret / 普通入口；<c>ref</c> 会变成额外一级指针参数并打乱整个调用，必须按值传递。
    /// 独立方法名避免重载歧义（同 objc_msgSendReplaceRegion 的写法）。EntryPoint 仍为原生 objc_msgSend。
    /// </remarks>
    [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
    public static partial nint objc_msgSendBlitCopy(nint receiver, nint selector,
        nint srcTexture, nuint srcSlice, nuint srcLevel, MTLOrigin srcOrigin, MTLSize srcSize,
        nint dstTexture, nuint dstSlice, nuint dstLevel, MTLOrigin dstOrigin);

    /// <summary>getBytes:bytesPerRow:fromRegion:mipmapLevel:——纹理像素读出（MTLRegion 48 字节按值传递）。</summary>
    /// <remarks>独立方法名避免重载歧义。结构参数按值传递（同 blit 拷贝的 ABI 口径）。EntryPoint 仍为原生 objc_msgSend。</remarks>
    [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
    public static partial nint objc_msgSendGetBytes(nint receiver, nint selector,
        nint bytes, nuint bytesPerRow, MTLRegion region, nuint level);

    /// <summary>
    /// texture2DDescriptorWithPixelFormat:width:height:mipmapped:——创建 2D 纹理描述符（autoreleased）。
    /// </summary>
    /// <remarks>独立方法名：pixelFormat/width/height 均 NSUInteger、mipmapped 为 BOOL，
    /// 与既有 (nuint,nuint,nuint,byte) 重载在 nint/nuint 隐式转换下存在歧义风险，显式独立声明。
    /// EntryPoint 仍为原生 objc_msgSend。</remarks>
    [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
    public static partial nint objc_msgSendTexture2DDescriptor(nint receiver, nint selector,
        nuint pixelFormat, nuint width, nuint height, byte mipmapped);

}
