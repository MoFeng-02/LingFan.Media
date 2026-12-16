using System;
using LingFan.Media.Abstractions;
using LingFan.Media.Apple.Shared;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Renderers.Metal;

/// <summary>
/// 渲染目标附加与解绑：句柄解析、平台守卫、Metal 上下文建立与释放。
/// </summary>
/// <remarks>
/// <para>两条句柄路径（Surface 直给 CAMetalLayer / macOS Pointer 自建图层）在解析出图层后
/// 汇入同一段上下文建立逻辑，避免两份等价的创建与回滚代码各自漂移。</para>
/// <para>Pointer 路径创建图层后立即释放 alloc 的 +1：view 与 MetalContext 各自 retain，
/// 本类不再持有，故不重复释放。</para>
/// <para>上下文建立失败时必须回滚已建对象再抛——否则 Attach 失败一次就泄漏一个设备与一条命令队列。</para>
/// </remarks>
public sealed partial class MetalRenderer
{
    /// <inheritdoc />
    public void Attach(IRenderTarget target)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(target);

        lock (_gate)
        {
            if (_disposed) return;

            if (_attached)
            {
                _logger?.LogWarning("Metal 渲染器已附加渲染目标，先 Detach 再 Attach。");
                Detach();
            }

            if (target.Width <= 0 || target.Height <= 0)
            {
                throw new ArgumentException(
                    $"渲染目标尺寸无效：{target.Width}x{target.Height}。", nameof(target));
            }

            // Metal 渲染器仅覆盖 Apple（macOS / iOS / Mac Catalyst）。其余平台 fail-fast 指明替代后端。
            if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsIOS() && !OperatingSystem.IsMacCatalyst())
            {
                throw new PlatformNotSupportedException(
                    "Metal 渲染器仅支持 Apple 平台（macOS / iOS / Mac Catalyst）。" +
                    "Windows 请使用 D3D11 渲染器；Linux 请使用 Vulkan 或 OpenGL 桌面渲染器；Android 请使用 OpenGL ES 渲染器。");
            }

            (nint layer, bool ownsLayer) = ResolveLayer(target);
            CreateContext(layer, target.Width, target.Height, ownsLayer);
        }
    }

    /// <summary>
    /// 从句柄解析出可用的 CAMetalLayer*，必要时为 macOS NSView* 创建并挂载图层。
    /// </summary>
    /// <param name="target">渲染目标。</param>
    /// <returns>图层句柄，以及本类是否持有该图层 alloc 产生的 +1 引用（需要释放）。</returns>
    private (nint Layer, bool OwnsLayer) ResolveLayer(IRenderTarget target)
    {
        if (target.HandleType == RenderHandleType.Surface)
        {
            // 宿主提供的 CAMetalLayer*（macOS/iOS 均支持）。宿主负责尺寸与挂载，本层强引用。
            if (target.NativeHandle is not nint surf || surf == nint.Zero)
            {
                throw new ArgumentException(
                    "Surface 句柄期望 CAMetalLayer*（IntPtr）。", nameof(target));
            }
            return (surf, false);
        }

        if (target.HandleType != RenderHandleType.Pointer)
        {
            throw new NotSupportedException(
                $"Metal 渲染器仅支持 {nameof(RenderHandleType.Surface)}（CAMetalLayer*）或 {nameof(RenderHandleType.Pointer)}（macOS NSView*），收到 {target.HandleType}。");
        }

        // macOS NSView*：创建 CAMetalLayer 并挂载；iOS / Mac Catalyst 的 Pointer(UIView) 因 CGRect 结构传参跨架构风险要求 Surface。
        if (!OperatingSystem.IsMacOS())
        {
            throw new PlatformNotSupportedException(
                "Metal 渲染器在 iOS / Mac Catalyst 上须以 RenderHandleType.Surface 传递 CAMetalLayer*（宿主负责尺寸与挂载）；Pointer(UIView) 路径仅 macOS 支持。");
        }
        if (target.NativeHandle is not nint view || view == nint.Zero)
        {
            throw new ArgumentException(
                "Pointer 句柄期望 NSView*（IntPtr）。", nameof(target));
        }

        AppleRuntime.objc_msgSend(view, AppleRuntime.Sel("setWantsLayer:"), (byte)1);
        nint metalLayerCls = AppleRuntime.Class("CAMetalLayer");
        nint metalLayer = AppleRuntime.AllocInit(metalLayerCls);
        AppleRuntime.objc_msgSend(view, AppleRuntime.Sel("setLayer:"), metalLayer);

        // AllocInit 返回 +1。view 与后续构造的 MetalContext 各自 retain 该图层，
        // 故本类必须释放 alloc 的 +1 以平衡引用计数——由 CreateContext 的单一出口完成。
        return (metalLayer, true);
    }

    /// <summary>
    /// 建立 Metal 上下文与着色管线；失败时回滚已建对象再抛。
    /// </summary>
    /// <param name="layer">CAMetalLayer*。</param>
    /// <param name="width">目标宽度。</param>
    /// <param name="height">目标高度。</param>
    /// <param name="ownsLayer">是否持有该图层 alloc 的 +1 引用，需在建立结束（无论成败）后释放。</param>
    private void CreateContext(nint layer, int width, int height, bool ownsLayer)
    {
        _attachedWidth = width;
        _attachedHeight = height;
        try
        {
            _context = new MetalContext(layer, width, height, _logger);
            _shaderPipeline = new MetalShaderPipeline(_context.Device, _context.Queue, _logger);
            _attached = true;
            _logger?.LogInformation(
                "[METAL-ATTACH] target={TW}x{TH} 图层={Layer}",
                width, height, layer);
        }
        catch
        {
            _shaderPipeline?.Dispose();
            _shaderPipeline = null;
            _context?.Dispose();
            _context = null;
            throw;
        }
        finally
        {
            // view 与 context 已各自 retain；成功与失败都必须平衡 alloc 的 +1，否则每次 Attach 泄漏一个图层。
            if (ownsLayer) AppleRuntime.objc_release(layer);
        }
    }

    /// <inheritdoc />
    public void Detach()
    {
        lock (_gate)
        {
            if (_disposed || !_attached) return;

            _shaderPipeline?.Dispose();
            _shaderPipeline = null;
            _context?.Dispose();
            _context = null;
            _attachedWidth = 0;
            _attachedHeight = 0;
            _attached = false;
            _logger?.LogDebug("Metal 渲染器已解绑渲染目标");
        }
    }
}
