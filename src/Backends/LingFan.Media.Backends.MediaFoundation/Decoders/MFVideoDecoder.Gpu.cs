using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.MediaFoundation.Concurrency;
using LingFan.Media.Backends.MediaFoundation.Interop;
using Vortice.Direct3D11;
using Vortice.DXGI;
using LingFan.Media.GPUShare.D3D11;

namespace LingFan.Media.Backends.MediaFoundation.Decoders;

// MFVideoDecoder 的 GPU 提取段（TryExtractGpuTexture/DiagnoseNonDxgiBuffer），部分类，由 MFVideoDecoder.Extract.cs 按职责拆分，编译期等价。
internal sealed partial class MFVideoDecoder
{
    /// <summary>
    /// 从 DXVA 输出 buffer 提取 GPU 纹理（零拷贝）。
    /// </summary>
    /// <remarks>
    /// <para>优先经当前激活渲染器生产者把 D3D11 纹理导入为 <see cref="IGpuTextureResource"/>（MF DXVA -> GPU 零拷贝上屏）；
    /// 导入不可用 / 失败（扩展缺失、纹理非共享、切片不兼容）-> 回落 <see cref="MfD3D11TextureResource"/>（D3D11 零拷贝）。
    /// 导入成功与否以行为副作用为准，绝不误报「零拷贝已生效」。</para>
    /// <para>依赖倒置：仅经 <see cref="IGpuFrameProducer"/> 抽象，不引用渲染器模块；
    /// COM 引用计数严守 GetResource 配对（成功导入时释放 tex 的 GetResource 引用，共享句柄由渲染器侧消费）。</para>
    /// </remarks>
    /// <param name="buffer">输出缓冲（IMFMediaBuffer）。</param>
    /// <param name="lifetimeOwner">需要随帧保活的原生引用（导入成功时钉住来源缓冲），由调用方挂到帧上。</param>
    private IGpuTextureResource? TryExtractGpuTexture(IntPtr buffer, out IDisposable? lifetimeOwner)
    {
        lifetimeOwner = null;
        Guid iidDxgi = MFConstants.IID_IMFDXGIBuffer;
        int hr = Marshal.QueryInterface(buffer, in iidDxgi, out IntPtr dxgi);
        if (hr < 0 || dxgi == IntPtr.Zero)
        {
            // 每帧都打 warning 会刷屏，故只深度诊断一次。
            if (!_loggedDxvaDiagOnce)
            {
                _loggedDxvaDiagOnce = true;
                DiagnoseNonDxgiBuffer(buffer, hr);
            }
            return null;
        }
        try
        {
            var getResource = MfVTable.Get<MfDxvaInterop.IMFDXGIBuffer_GetResource>(dxgi, 0);   // 绝对 3
            var getSub = MfVTable.Get<MfDxvaInterop.IMFDXGIBuffer_GetSubresourceIndex>(dxgi, 1); // 绝对 4

            Guid iidTex = MFConstants.IID_ID3D11Texture2D;
            hr = getResource(dxgi, ref iidTex, out IntPtr tex);
            if (hr < 0 || tex == IntPtr.Zero)
            {
                _logger.LogWarning("[DXVA-DIAG] IMFDXGIBuffer.GetResource(ID3D11Texture2D) 失败：HRESULT=0x{HR:X8}", hr);
                return null;
            }
            hr = getSub(dxgi, out uint sub);
            if (hr < 0)
            {
                Marshal.Release(tex); // COM 配对：GetResource 成功已 AddRef 纹理，getSub 失败须释放，否则纹理引用泄漏
                _logger.LogWarning("[DXVA-DIAG] IMFDXGIBuffer.GetSubresourceIndex 失败：HRESULT=0x{HR:X8}", hr);
                return null;
            }

            // GPU 零拷贝：D3D11 纹理 -> DXGI 共享 NT 句柄 -> 渲染器生产者导入为 GPU 纹理。
            if (_gpuProducer is not null)
            {
                try
                {
                    // 共享句柄导出统一走 GPUShare.D3D11（仓级互操作事实源）：
                    // QI IDXGIResource1（失败抛 COMException -> catch 回落，与原语义一致）-> CreateSharedHandle 导出 NT 句柄。
                    IntPtr dxgiRes1 = D3D11Interop.QueryInterface(tex, D3D11Interop.IID_IDXGIResource1);
                    nint sharedHandle;
                    try
                    {
                        sharedHandle = D3D11Interop.CreateSharedHandle(
                            dxgiRes1, D3D11Interop.SharedResourceReadWrite);
                    }
                    finally
                    {
                        D3D11Interop.Release(dxgiRes1);
                    }
                    int arrayLayers = (int)D3D11Interop.GetTexture2DDesc(tex).ArraySize;
                    var source = new GpuFrameImportSource
                    {
                        Kind = GpuFrameImportKind.D3D11SharedHandle,
                        Handle = sharedHandle,
                        Width = _width,
                        Height = _height,
                        Format = PixelFormat.NV12,
                        SubresourceIndex = (int)sub,
                        ArrayLayers = arrayLayers,
                    };
                // TryImport 调用即把共享句柄所有权转移给生产者；无论导入成功或失败，生产者均负责 CloseHandle，
                // 调用方（解码器）不得再关闭，避免与生产者双关（S_OK不等于被接受）。
                if (_gpuProducer.TryImport(source, out var gpuTex) && gpuTex is not null)
                {
                    // 导入成功：GPU 纹理已绑定外部内存，原 tex 的 GetResource 引用可回收；句柄所有权已由生产者接管。
                    Marshal.Release(tex);
                    // 切片保活：来源 buffer 释放后解码器即可把该 DXVA 切片复用给下一帧，
                    // 必须钉住它直到帧释放，否则渲染器可能采样到已被覆写的切片。
                    Marshal.AddRef(buffer);
                    lifetimeOwner = new ComBufferOwner(buffer);
                    return gpuTex;
                }
            }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[DXVA-FRAMEPATH] GPU 零拷贝导入异常，回落 D3D11 资源。");
                }
            }

            // 切片保活：纹理视图活着不等于 DXVA 切片不被解码器复用给下一帧，必须钉住来源 buffer
            // 到本资源释放（与 MfDxgiTextureExtractor 同一做法）。
            Marshal.AddRef(buffer);
            try
            {
                return new MfD3D11TextureResource(tex, _width, _height, PixelFormat.NV12, (int)sub, buffer);
            }
            catch
            {
                Marshal.Release(buffer);
                Marshal.Release(tex);
                throw;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[DXVA-DIAG] DXVA 纹理提取异常，回落软解拷贝");
            return null;
        }
        finally
        {
            Marshal.Release(dxgi);
        }
    }

    /// <summary>
    /// DXVA 已激活（PROVIDES_SAMPLES=True）但输出 buffer 不支持 <c>IMFDXGIBuffer</c> 时的一次性深度诊断。
    /// 说明解码输出落在了系统内存：解码本身可能仍是硬解，但零拷贝提取失败。
    /// 本方法摊开 buffer 真实身份（是否仍是 IMFMediaBuffer / IMF2DBuffer / ID3D11Texture2D）与
    /// 输出媒体类型属性（subtype / NominalRange / DefaultStride），用于定位「读回」的成因。
    /// 诊断手段：IID 与 Lock 槽位均取 SDK 权威正确值（IID 写错会令所有 QI 假阴性）；
    /// Lock 复用真实 CPU 路径的 vtable 槽位 0/1/2，不依赖 QI，故即使 QI 仍异常也能给出真值。
    /// </summary>
    private void DiagnoseNonDxgiBuffer(IntPtr buffer, int dxgiHr)
    {
        try
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("[DXVA-DIAG] 输出 buffer 非 IMFDXGIBuffer(QI=0x").Append(dxgiHr.ToString("X8")).Append(") → 深度诊断：");

            // (1) buffer 是否仍是有效 IMFMediaBuffer（用 SDK 权威 IID，真值）
            int hrMb = Marshal.QueryInterface(buffer, in MFConstants.IID_IMFMediaBuffer, out IntPtr mb);
            bool isMb = hrMb >= 0;
            sb.Append(" IMFMediaBuffer=").Append(isMb ? "是" : "否");
            if (isMb)
            {
                // (2) 真值校验：直接 Lock（复用 CPU 路径 vtable 槽位 0/1/2）取长度，确认是系统内存 NV12。
                //    若 Lock 成功且长度约等于_outputBufferSize(cbSize)，则确认「解码器产出系统内存读回 buffer」。
                try
                {
                    var lockDel = MfVTable.Get<IMFMediaBuffer_Lock>(mb, 0);
                    var unlockDel = MfVTable.Get<IMFMediaBuffer_Unlock>(mb, 1);
                    var getLen = MfVTable.Get<IMFMediaBuffer_GetCurrentLength>(mb, 2);
                    if (getLen(mb, out uint len) >= 0) sb.Append(" len=").Append(len);
                    if (lockDel(mb, out IntPtr _, out uint _, out uint _) >= 0)
                    {
                        sb.Append(" Lock=OK");
                        unlockDel(mb);
                    }
                    else sb.Append(" Lock=FAIL");
                }
                catch (Exception lex) { sb.Append(" Lock=异常(").Append(lex.GetType().Name).Append(")"); }
                Marshal.Release(mb);
            }

            // (3) 是否 DXVA2( D3D9 )表面：微软 H264 解码器在部分配置下内部走 DXVA2 而非 DXGI，
            //    此时 buffer 实现 IMF2DBuffer，零拷贝须走 D3D9 路径而非 IMFDXGIBuffer。
            int hr2d = Marshal.QueryInterface(buffer, in MFConstants.IID_IMF2DBuffer, out IntPtr b2d);
            sb.Append(" | IMF2DBuffer=").Append(hr2d >= 0 ? "是" : "否");
            if (hr2d >= 0) Marshal.Release(b2d);

            // (4) 是否直接包了 ID3D11Texture2D（极少数 MFT 不经 IMFDXGIBuffer 直接包纹理）
            int hrTex = Marshal.QueryInterface(buffer, in MFConstants.IID_ID3D11Texture2D, out IntPtr tex);
            sb.Append(" | ID3D11Texture2D=").Append(hrTex >= 0 ? "是" : "否");
            if (hrTex >= 0) Marshal.Release(tex);

            // (5) 输出媒体类型属性：subtype / NominalRange / DefaultStride
            if (_outputTypePtr != IntPtr.Zero)
            {
                var getGuid = MfVTable.Get<IMFMediaType_GetGuid>(_outputTypePtr, 7);
                Guid subKey = MFConstants.MF_MT_SUBTYPE;
                if (getGuid(_outputTypePtr, ref subKey, out Guid sub) >= 0)
                    sb.Append(" | outSubtype=").Append(sub.ToString("B").Substring(0, 8));
                var getU32 = MfVTable.Get<IMFAttributes_GetUINT32>(_outputTypePtr, 4);
                Guid nrKey = MFConstants.MF_MT_VIDEO_NOMINAL_RANGE;
                int hrNr = getU32(_outputTypePtr, ref nrKey, out uint nr);
                sb.Append(" | NominalRange=").Append(hrNr >= 0 ? nr.ToString() : "缺失");
                Guid strideKey = MFConstants.MF_MT_DEFAULT_STRIDE;
                int hrSt = getU32(_outputTypePtr, ref strideKey, out uint st);
                sb.Append(" | DefaultStride=").Append(hrSt >= 0 ? ((int)st).ToString() : "缺失");
            }

            _logger.LogWarning(sb.ToString());
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[DXVA-DIAG] 深度诊断自身异常（忽略）");
        }
    }

    /// <summary>COM 引用保活所有者：释放时归还一次引用（幂等）。</summary>
    private sealed class ComBufferOwner(IntPtr ptr) : IDisposable
    {
        private IntPtr _ptr = ptr;

        /// <inheritdoc/>
        public void Dispose()
        {
            IntPtr p = Interlocked.Exchange(ref _ptr, IntPtr.Zero);
            if (p != IntPtr.Zero) Marshal.Release(p);
        }
    }
}
