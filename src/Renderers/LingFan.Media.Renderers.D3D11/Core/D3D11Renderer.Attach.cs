using LingFan.Media.Renderers.D3D11.DirectComposition;
using LingFan.Media.Renderers.D3D11.Shaders;

namespace LingFan.Media.Renderers.D3D11;

// D3D11Renderer 的渲染目标挂接职责段（部分类，按职责拆分，编译期等价）。
// 主文件持有字段/构造/属性与 Dispose 族；帧路径在 FramePaths 分部。
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed partial class D3D11Renderer
{
// Attach 创建 SwapChain（优先 DirectComposition 合成，回退 HWND）；Detach 释放会话资源。
    /// <inheritdoc/>
    public void Attach(IRenderTarget target)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(target);

        lock (_gate)
        {
            if (_disposed) return; // 锁外已检查，二次确认防御竞态

            if (_attached)
            {
                _logger.LogWarning("D3D11 渲染器已附加渲染目标，先 Detach 再 Attach。");
                Detach();
            }

            // 验证渲染目标句柄类型
            if (target.HandleType != RenderHandleType.Pointer)
            {
                throw new NotSupportedException(
                    $"D3D11 渲染器仅支持 {nameof(RenderHandleType.Pointer)} 句柄类型，收到 {target.HandleType}。");
            }

            if (target.NativeHandle is not IntPtr hwnd || hwnd == IntPtr.Zero)
            {
                throw new ArgumentException(
                    "渲染目标的原生句柄无效——期望 IntPtr 类型的 HWND。", nameof(target));
            }

            if (target.Width <= 0 || target.Height <= 0)
            {
                throw new ArgumentException(
                    $"渲染目标尺寸无效：{target.Width}x{target.Height}。", nameof(target));
            }

            // 获取 DXGI 工厂（通过设备链获取，确保同一适配器）
            using var dxgiDevice = _device.QueryInterface<IDXGIDevice>();
            using var adapter = dxgiDevice.GetParent<IDXGIAdapter>();
            using var factory = adapter.GetParent<IDXGIFactory2>();

            // 创建 SwapChainDescription1（DXGI 1.2+，支持 FlipDiscard）
            var swapChainDesc = new SwapChainDescription1(
                (uint)target.Width,                        // Width
                (uint)target.Height,                       // Height
                Format.B8G8R8A8_UNorm,                     // Format
                false,                                      // Stereo
                Vortice.DXGI.Usage.RenderTargetOutput,     // BufferUsage（DXGI.Usage）
                2u,                                         // BufferCount
                Scaling.Stretch,                            // Scaling
                SwapEffect.FlipDiscard,                    // SwapEffect
                AlphaMode.Ignore,                          // AlphaMode
                SwapChainFlags.None);                       // Flags

            // 创建 SwapChain 及后续资源——若中途失败必须清理已创建的 COM 对象
            // （_attached 尚未设为 true，Detach() 不会清理，需 try-catch 兜底）
            try
            {
                // 优先使用 DirectComposition（无空域渲染）
                // CreateSwapChainForComposition + DComp Visual 合成到窗口——视频帧不作为独立原生窗口
                // 诊断门控 LINGFAN_D3D11_FORCE_HWND=1：跳过 DComp，直接走 HWND SwapChain
                // （用于二分「合成层 vs 渲染层」责任，默认不生效）
                bool dcompSuccess = false;
                if (!D3D11Diagnostics.ForceHwnd)
                {
                    try
                    {
                        _swapChain = factory.CreateSwapChainForComposition(_device, swapChainDesc, null);
                        _dcomp = new D3D11CompositionInterop();
                        dcompSuccess = _dcomp.TryInitialize(hwnd, _swapChain.NativePointer);
                    }
                    catch
                    {
                        dcompSuccess = false;
                    }
                }

                if (!dcompSuccess)
                {
                    // DirectComposition 不可用（旧版 Windows / 无桌面合成）——回退到 HWND SwapChain
                    _dcomp?.Dispose();
                    _dcomp = null;
                    _swapChain?.Dispose();
                    _swapChain = factory.CreateSwapChainForHwnd(
                        _device,
                        hwnd,
                        swapChainDesc,
                        null,   // 无全屏描述（窗口模式）
                        null);  // 无输出限制
                }

                // 获取 BackBuffer（_swapChain 在上方分支中已赋值——Composition 或 Hwnd 路径）
                _backBuffer = _swapChain!.GetBuffer<ID3D11Texture2D>(0);

                // 创建 RenderTargetView（用于 Clear）
                _renderTargetView = _device.CreateRenderTargetView(_backBuffer, null);
            }
            catch
            {
                // 清理已创建的部分资源，防止 COM 泄漏
                ReleaseSessionResources();
                throw;
            }

            _attached = true;

            // 音画同步：呈现提前量在字段处按 60Hz 端到端延迟（40ms）标定，Attach 不重算；
            // 非 60Hz 显示器用 LINGFAN_SYNC_LEAD_MS 在 VideoPipeline 侧叠加微调。

            // 一次性附加诊断：摊开几何与线程归属。
            // DirectComposition 要求视觉树（CreateTargetForHwnd / SetRoot / Commit）在【拥有该窗口
            //    且有消息泵】的线程上操作。若 窗口线程 不等于 Attach 线程 且 合成=DComp，属已知误用形态
            //    （表现为帧不更新 / 撕裂 / 延迟累积）。此行日志把该事实直接摆出来，无需推测。
            var bbDesc = _backBuffer!.Description;
            (uint winTid, uint curTid) = D3D11Diagnostics.InspectThreadAffinity(hwnd);
            _logger.LogInformation(
                "[D3D11-ATTACH] target={TW}x{TH} backbuffer={BW}x{BH} 合成={Comp} " +
                "SwapEffect=FlipDiscard/BufferCount=2 SyncInterval={Sync} | " +
                "窗口线程={WinTid} Attach线程={CurTid} 同线程={SameThread} | DUMP={Dump}",
                target.Width, target.Height, bbDesc.Width, bbDesc.Height,
                _dcomp is not null ? "DirectComposition" : "HWND",
                D3D11Diagnostics.SyncInterval,
                winTid, curTid, winTid == curTid, D3D11Diagnostics.DumpCount);
        }
    }

    /// <inheritdoc/>
    public void Detach()
    {
        lock (_gate)
        {
            if (_disposed || !_attached) return;

            ReleaseSessionResources();
            _attached = false;
            _logger.LogDebug("D3D11 渲染器已解绑渲染目标");
        }
    }

}
