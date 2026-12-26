using System;
using System.Runtime.InteropServices;

namespace LingFan.Media.Renderers.OpenGL;

/// <summary>
/// Linux 导入分部：EGL_EXT_image_dma_buf_import（VAAPI dma_buf -> GL 纹理），含平面属性表与纹理参数。
/// </summary>
public sealed partial class OpenGLGpuFrameProducer
{
    private unsafe bool TryImportLinuxVaApi(GpuFrameImportSource source, out IGpuTextureResource? texture)
    {
        texture = null;

        // 须先建立并绑定 EGL/GL 上下文：EGL 扩展函数经 eglGetProcAddress 解析，仅当 EGL 上下文 current 时返回有效指针。
        // 可用性探测必须发生在 MakeCurrent 之后，否则误判"不可用"并经静态缓存永久禁用零拷贝路径。
        // 整个 EGL 段须在同一锁内串行（同 WGL 路径：共享组所有者上下文不能并发 current 于两线程）。
        // 上下文就绪/绑定在 try 内：这两步自身抛异常时 fd 尚未被消费，由 catch 统一关闭防泄漏。
        lock (_glContext.GlAccessLock)
        lock (_glContext.Lifetime.SyncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            nint eglImageY = nint.Zero, eglImageUV = nint.Zero;
            uint texY = 0, texUV = 0;
            int fd = source.Handle == IntPtr.Zero ? -1 : (int)source.Handle;
            bool currentHeld = false;

            // 导入格式门控（fail-closed）：本路径按双平面语义导入——NV12（Y 作 R8、UV 作 GR88）与
            // P010（Y 作 R16、UV 作 GR16）。其它 fourcc 平面布局不同，EGL 可能接受导入而采样结果语义错误，故显式拒绝。
            if (!TryResolvePlaneFourcc(source, out int yFourcc, out int uvFourcc, out uint bytesPerSample, out bool uvSingleChannel, out string? rejectReason))
            {
                _logger?.LogWarning(
                    "[OPENGL-ZEROCOPY] dma_buf 布局不可导入（{Reason}），回落 CPU 传输。", rejectReason);
                CloseAllSourceFds(source);
                source.LifetimeOwner?.Dispose(); // 失败出口：钉扎所有者归生产者释放（契约）
                return false;
            }

            try
            {
                _glContext.EnsureCreated();
                _glContext.MakeCurrent();
                currentHeld = true;
                if (!EglDmaBufImport.IsEglDmaBufImportAvailable())
                {
                    _logger?.LogWarning("[OPENGL-ZEROCOPY] EGL_EXT_image_dma_buf_import 不可用，回落软件解码。");
                    CloseAllSourceFds(source); // 失败出口：fd 尚未被消费，须关闭防泄漏（单一责任人）
                    source.LifetimeOwner?.Dispose(); // 失败出口：钉扎所有者归生产者释放（契约）
                    return false;
                }

                nint display = _glContext.OffscreenDisplay; // EGLDisplay（离屏共享组所有者）

                // 显示级能力自报（S_OK不等于被接受）：函数指针可解析 不等于 本显示支持 dma_buf 导入；
                // Mesa 对不支持导入的显示直接以 EGL_BAD_PARAMETER 拒绝 eglCreateImageKHR。
                nint dispExtsPtr = EglNative.eglQueryString(display, EglNative.EglDeviceExtensions);
                string dispExts = dispExtsPtr != nint.Zero
                    ? System.Runtime.InteropServices.Marshal.PtrToStringUTF8(dispExtsPtr) ?? string.Empty
                    : string.Empty;
                if (!dispExts.Contains("EGL_EXT_image_dma_buf_import", StringComparison.Ordinal))
                {
                    _logger?.LogWarning(
                        "[OPENGL-ZEROCOPY] 离屏显示缺 EGL_EXT_image_dma_buf_import —— 本显示不支持 dma_buf 导入，回落软件解码。");
                    CloseAllSourceFds(source); // 失败出口：fd 尚未被消费，须关闭防泄漏（单一责任人）
                    source.LifetimeOwner?.Dispose(); // 失败出口：钉扎所有者归生产者释放（契约）
                    return false;
                }

                // DRM_FORMAT_MOD_INVALID（0x00FFFFFFFFFFFFFF）不可进导入属性表（驱动必拒）：按无 modifier（线性）处理。
                const ulong DrmFormatModInvalid = 0x00FFFFFFFFFFFFFFUL;
                bool hasModifier = source.DrmModifier != 0 && source.DrmModifier != DrmFormatModInvalid;

                uint yOffset = source.PlaneOffsets?.Length > 0 ? source.PlaneOffsets[0] : 0u;
                uint yPitch = source.PlanePitches?.Length > 0 ? source.PlanePitches[0] : (uint)source.Width * bytesPerSample;

                // Y 平面：单平面（NV12 为 R8、P010 为 R16）。composed 双平面共享同一 fd。
                eglImageY = CreateDmaBufPlaneImage(display, fd, source.Width, source.Height, yOffset, yPitch, yFourcc, hasModifier, source.DrmModifier);
                if (eglImageY == nint.Zero && hasModifier)
                {
                    // tiling 源（Y_TILED 等）按 linear 导入是定义性错误（数据布局不匹配 -> 马赛克）——不降级。
                    // 显示侧 modifiers 列表不支持该组合时，正确出路是 CPU 传输（画面正确，无零拷贝）。
                    _logger?.LogWarning(
                        "[OPENGL-ZEROCOPY] Y 平面带 modifier 导入被拒（eglErr=0x{Err:X8}，modifier=0x{Mod:X16}）——本显示不支持该 tiling 组合，回落 CPU 传输（画面正确，无零拷贝）。",
                        EglNative.eglGetError(), source.DrmModifier);
                    LogDisplayDmaBufModifiers(display, yFourcc);
                    CloseAllSourceFds(source); // 失败出口：fd 尚未被消费，须关闭防泄漏（单一责任人）
                    source.LifetimeOwner?.Dispose(); // 失败出口：钉扎所有者归生产者释放（契约）
                    return false;
                }
                if (eglImageY == nint.Zero)
                {
                    _logger?.LogWarning(
                        "[OPENGL-ZEROCOPY] eglCreateImageKHR(Y 平面) 失败 eglErr=0x{Err:X8} —— fourcc=0x{Fourcc:X8} modifier=0x{Mod:X16} pitch={Pitch} offset={Offset} 尺寸={W}x{H} display=0x{Dsp:X8}，回落软件解码。",
                        EglNative.eglGetError(), (uint)source.DrmFourcc, source.DrmModifier, yPitch, yOffset,
                        source.Width, source.Height, display);
                    CloseAllSourceFds(source); // 失败出口：fd 尚未被消费，须关闭防泄漏（单一责任人）
                    source.LifetimeOwner?.Dispose(); // 失败出口：钉扎所有者归生产者释放（契约）
                    return false;
                }

                // UV 平面：与 Y 同 fd、独立 offset/pitch、同 modifier。
                // NV12 为交错双通道（宽/2 × 高/2）；P010 为单通道全宽（宽 × 高/2，U/V 为相邻样本，由着色器按色度对取值）。
                int uvImageWidth = uvSingleChannel ? source.Width : source.Width / 2;
                int uvImageHeight = source.Height / 2;
                uint uvOffset = source.PlaneOffsets?.Length > 1 ? source.PlaneOffsets[1]
                    : (uint)(source.Height * (source.PlanePitches?.Length > 0 ? source.PlanePitches[0] : (uint)source.Width * bytesPerSample));
                uint uvPitch = source.PlanePitches?.Length > 1 ? source.PlanePitches[1] : (uint)source.Width * bytesPerSample;
                eglImageUV = CreateDmaBufPlaneImage(display, fd, uvImageWidth, uvImageHeight, uvOffset, uvPitch, uvFourcc, hasModifier, source.DrmModifier);
                if (eglImageUV == nint.Zero)
                {
                    _logger?.LogWarning(
                        "[OPENGL-ZEROCOPY] eglCreateImageKHR(UV 平面) 失败 eglErr=0x{Err:X8} —— fourcc=0x{Fourcc:X8} modifier=0x{Mod:X16} pitch={Pitch} offset={Offset} 尺寸={W}x{H} useModifier={UseModifier}，回落软件解码。",
                        EglNative.eglGetError(), (uint)uvFourcc, source.DrmModifier, uvPitch, uvOffset,
                        uvImageWidth, uvImageHeight, hasModifier);
                    LogDisplayDmaBufModifiers(display, uvFourcc);
                    // 失败出口：Y 平面 EGLImage 已建须销毁；fd 尚未被消费，须关闭防泄漏（单一责任人）
                    EglDmaBufImport.EglDestroyImageKHR(display, eglImageY);
                    CloseAllSourceFds(source);
                    source.LifetimeOwner?.Dispose(); // 失败出口：钉扎所有者归生产者释放（契约）
                    return false;
                }

                GLNative.glGenTextures(1, &texY);
                GLNative.glBindTexture(GLNative.GlTexture2DConst, texY);
                EglDmaBufImport.GlEGLImageTargetTexture2DOES((uint)GLNative.GlTexture2DConst, eglImageY);
                SetDmaBufTexParams();

                GLNative.glGenTextures(1, &texUV);
                GLNative.glBindTexture(GLNative.GlTexture2DConst, texUV);
                EglDmaBufImport.GlEGLImageTargetTexture2DOES((uint)GLNative.GlTexture2DConst, eglImageUV);
                SetDmaBufTexParams();

                texture = new GLDmaBufNv12Texture(
                    width: source.Width, height: source.Height, format: source.Format,
                    yTexture: texY, uvTexture: texUV,
                    eglDisplay: display, eglImageY: eglImageY, eglImageUV: eglImageUV,
                    glContext: _glContext,
                    lifetimeOwner: source.LifetimeOwner,
                    uvSingleChannel: uvSingleChannel,
                    uvTextureWidth: uvImageWidth,
                    ownedFds: GetUniqueSourceFds(source));

                // fd 已被两个 EGLImage 导入（dma_buf 由 EGLImage 持有独立引用），关闭 fd 防泄漏（单一责任人）
                return true;
            }
            catch
            {
                if (texY != 0) GLNative.glDeleteTextures(1, &texY);
                if (texUV != 0) GLNative.glDeleteTextures(1, &texUV);
                if (eglImageY != nint.Zero) EglDmaBufImport.EglDestroyImageKHR(_glContext.OffscreenDisplay, eglImageY);
                if (eglImageUV != nint.Zero) EglDmaBufImport.EglDestroyImageKHR(_glContext.OffscreenDisplay, eglImageUV);
                CloseAllSourceFds(source); // 失败出口：fd 尚未被消费，须关闭防泄漏
                source.LifetimeOwner?.Dispose(); // 失败出口：钉扎所有者归生产者释放（契约）
                throw;
            }
            finally
            {
                // 仅在 MakeCurrent 成功后才解绑（同 Win32 分部：上下文就绪/绑定自身失败时无 current 可解）。
                if (currentHeld)
                    _glContext.ReleaseCurrent();
            }
        }
    }

    /// <summary>诊断：查询并打印显示侧指定 fourcc 支持的 dma_buf modifier 列表与 external_only 标志（EGL_EXT_image_dma_buf_import_modifiers）。</summary>
    private unsafe void LogDisplayDmaBufModifiers(nint display, int drmFourcc)
    {
        int num = 0;
        if (!EglDmaBufImport.TryQueryDmaBufModifiers(display, drmFourcc, null, null, 0, &num) || num <= 0)
        {
            _logger?.LogInformation(
                "[OPENGL-ZEROCOPY] 显示对 fourcc=0x{Fourcc:X8} 的 modifier 查询为空/失败——导入支持面可能以 linear 为限。",
                drmFourcc);
            return;
        }
        var modifiers = new ulong[num];
        var externalOnly = new int[num];
        fixed (ulong* m = modifiers)
        fixed (int* e = externalOnly)
        {
            int count = num;
            _ = EglDmaBufImport.TryQueryDmaBufModifiers(display, drmFourcc, m, e, num, &count);
        }
        var list = string.Join(
            ", ",
            modifiers.Take(num).Select((v, i) => $"0x{v:X16}{(externalOnly[i] != 0 ? "(external_only)" : string.Empty)}"));
        _logger?.LogInformation(
            "[OPENGL-ZEROCOPY] 显示 fourcc=0x{Fourcc:X8} 支持的 modifier：{List}",
            drmFourcc,
            list);
    }

    /// <summary>构造并创建单平面 dma_buf EGLImage（R8 / GR88）；失败返回 Zero（eglGetError 可查）。</summary>
    private static unsafe nint CreateDmaBufPlaneImage(
        nint display, int fd, int width, int height, uint offset, uint pitch, int drmFourcc, bool withModifier, ulong modifier)
    {
        var attribs = BuildDmaBufPlaneAttribs(fd, width, height, offset, pitch, drmFourcc, withModifier, modifier);
        fixed (int* p = attribs)
        {
            // dma_buf 导入：ctx 与 clientBuffer 均须 EGL_NO_*（零）——五参签名缺一即实参错位（见 EglDmaBufImport）。
            return EglDmaBufImport.EglCreateImageKHR(display, nint.Zero, (uint)EglDmaBufImport.EglLinuxDmaBufExt, nint.Zero, p);
        }
    }

    /// <summary>构造单平面 dma_buf EGLImage 属性表（R8 / GR88 等单平面格式）。</summary>
    /// <remarks>平面数由出现的最高平面号属性推断（EGL 无 PLANE_COUNT 键），单平面表止于 PLANE0_*。</remarks>
    private static int[] BuildDmaBufPlaneAttribs(
        int fd, int width, int height, uint offset, uint pitch, int drmFourcc, bool hasModifier, ulong modifier)
    {
        if (hasModifier)
        {
            return new[]
            {
                EglDmaBufImport.EglWidth, width,
                EglDmaBufImport.EglHeight, height,
                EglDmaBufImport.EglDmaBufPlane0FdExt, fd,
                EglDmaBufImport.EglDmaBufPlane0OffsetExt, (int)offset,
                EglDmaBufImport.EglDmaBufPlane0PitchExt, (int)pitch,
                EglDmaBufImport.EglDmaBufPlane0ModifierLoExt, (int)(modifier & 0xFFFFFFFF),
                EglDmaBufImport.EglDmaBufPlane0ModifierHiExt, (int)(modifier >> 32),
                EglDmaBufImport.EglLinuxDrmFourccExt, drmFourcc,
                EglDmaBufImport.EglNone,
            };
        }
        return new[]
        {
            EglDmaBufImport.EglWidth, width,
            EglDmaBufImport.EglHeight, height,
            EglDmaBufImport.EglDmaBufPlane0FdExt, fd,
            EglDmaBufImport.EglDmaBufPlane0OffsetExt, (int)offset,
            EglDmaBufImport.EglDmaBufPlane0PitchExt, (int)pitch,
            EglDmaBufImport.EglLinuxDrmFourccExt, drmFourcc,
            EglDmaBufImport.EglNone,
        };
    }

    /// <summary>关闭 Linux dma_buf 文件描述符（导入完成后由导入方负责关闭，防 fd 泄漏）。</summary>
    [LibraryImport("libc")]
    private static partial int close(int fd);

    private static void CloseFd(int fd)
    {
        if (fd >= 0) _ = close(fd);
    }

    /// <summary>收集导入源携带的全部 dma_buf fd，按数值去重。</summary>
    /// <param name="source">解码侧交付的导入源（fd 所有权自 TryImport 调用起归本生产者）。</param>
    /// <returns>每个有效 fd 只出现一次的所有权列表。</returns>
    internal static int[] GetUniqueSourceFds(GpuFrameImportSource source)
    {
        int handle = source.Handle == IntPtr.Zero ? -1 : (int)source.Handle;
        var unique = new List<int>();
        if (handle >= 0) unique.Add(handle);
        if (source.PlaneFds is { Length: > 0 } fds)
            foreach (int fd in fds)
                if (fd >= 0 && !unique.Contains(fd)) unique.Add(fd);
        return unique.ToArray();
    }

    /// <summary>失败路径立即关闭全部源 fd；成功导入的 fd 随纹理最终销毁释放。</summary>
    /// <param name="source">所有权已转移的导入源。</param>
    private static void CloseAllSourceFds(GpuFrameImportSource source)
    {
        foreach (int fd in GetUniqueSourceFds(source)) CloseFd(fd);
    }

    /// <summary>解析导入源的双平面 EGL fourcc（fail-closed 判据）。</summary>
    /// <param name="source">解码侧交付的导入源。</param>
    /// <param name="yFourcc">Y 平面 fourcc（NV12 为 R8、P010 为 R16）。</param>
    /// <param name="uvFourcc">UV 平面 fourcc（NV12 为 GR88、P010 为 R16 单通道全宽）。</param>
    /// <param name="bytesPerSample">每样本字节数（NV12=1、P010=2），用于缺省步幅推算。</param>
    /// <param name="uvSingleChannel">UV 平面是否为单通道纹理（P010：U/V 为相邻样本）。</param>
    /// <param name="reason">拒绝原因（可导入时为 <see langword="null"/>），供日志诊断。</param>
    /// <returns><see langword="true"/>=可按双平面导入；<see langword="false"/>=须拒绝并回落 CPU 传输。</returns>
    private static bool TryResolvePlaneFourcc(
        GpuFrameImportSource source, out int yFourcc, out int uvFourcc, out uint bytesPerSample,
        out bool uvSingleChannel, out string? reason)
    {
        const int DrmFourccNv12 = 0x3231564E; // DRM_FORMAT_NV12
        const int DrmFourccP010 = 0x30313050; // DRM_FORMAT_P010
        const int DrmFormatR8 = 0x20203852;   // DRM_FORMAT_R8
        const int DrmFormatGr88 = 0x38385247; // DRM_FORMAT_GR88
        const int DrmFormatR16 = 0x20363152;  // DRM_FORMAT_R16

        if (source.DrmFourcc == DrmFourccNv12)
        {
            yFourcc = DrmFormatR8;
            uvFourcc = DrmFormatGr88;
            bytesPerSample = 1;
            uvSingleChannel = false;
        }
        else if (source.DrmFourcc == DrmFourccP010)
        {
            // P010 的 UV 平面按 R16 全宽导入：GR16（双通道）在部分显示上不被支持（R16 已由 Y 平面验证可用），
            // 交错样本即相邻 texel，由着色器按色度对取值。
            yFourcc = DrmFormatR16;
            uvFourcc = DrmFormatR16;
            bytesPerSample = 2;
            uvSingleChannel = true;
        }
        else
        {
            yFourcc = 0;
            uvFourcc = 0;
            bytesPerSample = 0;
            uvSingleChannel = false;
            reason = $"fourcc=0x{(uint)source.DrmFourcc:X8} 非 NV12/P010";
            return false;
        }

        if (source.PlaneFds is { Length: > 1 } fds)
        {
            int handle = source.Handle == IntPtr.Zero ? -1 : (int)source.Handle;
            foreach (int f in fds)
            {
                if (f != handle)
                {
                    reason = "多对象非 composed（平面 fd 与主 fd 不一致）";
                    return false;
                }
            }
        }
        reason = null;
        return true;
    }

    // 单平面 R8 / 双通道 GR88 EGLImage 纹理须显式设过滤/环绕参数：默认 MIN_FILTER 为 NEAREST_MIPMAP_LINEAR
    // 且无 mipmap -> 纹理「不完整」，采样恒返回 (0,0,0,1)。必须置 LINEAR + CLAMP_TO_EDGE 才能正常采样。
    private const int GlTexMinFilter = 0x2801;
    private const int GlTexMagFilter = 0x2800;
    private const int GlTexWrapS = 0x2802;
    private const int GlTexWrapT = 0x2803;
    private const int GlLinear = 0x2601;
    private const int GlClampToEdge = 0x812F;

    private static void SetDmaBufTexParams()
    {
        GLNative.glTexParameteri((uint)GLNative.GlTexture2DConst, (uint)GlTexMinFilter, GlLinear);
        GLNative.glTexParameteri((uint)GLNative.GlTexture2DConst, (uint)GlTexMagFilter, GlLinear);
        GLNative.glTexParameteri((uint)GLNative.GlTexture2DConst, (uint)GlTexWrapS, GlClampToEdge);
        GLNative.glTexParameteri((uint)GLNative.GlTexture2DConst, (uint)GlTexWrapT, GlClampToEdge);
    }
}
