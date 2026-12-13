namespace LingFan.Media.GPUShare.EGL;

/// <summary>
/// EGL_EXT_image_dma_buf_import 零拷贝导入互操作（Linux 路径：dmabuf -> EGLImage -> GL 纹理）。
/// </summary>
/// <remarks>
/// <para><b>归属</b>：GPU 胶水层（GPUShare.EGL）——dma_buf 导入常量与扩展符号唯一真源，
/// 渲染器（Renderers.OpenGL 等）作为消费方引用；禁止在其他工程复刻本常量表
/// （同一套常量两处维护会整块错位，使 dma_buf 导入恒 <c>EGL_BAD_PARAMETER</c>）。</para>
/// <para><b>签名铁律</b>：<c>eglCreateImageKHR</c> 必须五参（dpy, ctx, target, clientBuffer, attrib_list）——
/// 缺 clientBuffer 会使 x64 实参整体错位一格（attribs 指针落进 buffer 槽、attrib_list 读栈上垃圾），
/// 实现层恒报 <c>EGL_BAD_PARAMETER</c>，与显示/参数无关。</para>
/// <para><b>调用约定</b>：EGL/GL 扩展为平台默认 ABI，函数指针统一 <c>delegate* unmanaged</c>（零反射）。</para>
/// </remarks>
public static unsafe class EglDmaBufImport
{
    // EGL_EXT_image_dma_buf_import 常量（EGL/eglext.h 官方值）。
    // 键值须逐个照头文件填写：整表错位一格、或混入不存在的 "PLANE_COUNT" 键，
    // 都会使 dma_buf 导入恒报 EGL_BAD_PARAMETER。
    /// <summary>EGL_IMAGE_TARGET（OES 目标枚举）。</summary>
    public const int EglImageTarget = 0x30D1;          // EGL_IMAGE_TARGET (OES 目标枚举)
    /// <summary>EGL_LINUX_DMA_BUF_EXT：eglCreateImageKHR 的 dma_buf 导入 target。</summary>
    public const int EglLinuxDmaBufExt = 0x3270;       // EGL_LINUX_DMA_BUF_EXT
    /// <summary>EGL_WIDTH：导入属性表的图像宽度键。</summary>
    public const int EglWidth = 0x3057;                // EGL_WIDTH
    /// <summary>EGL_HEIGHT：导入属性表的图像高度键。</summary>
    public const int EglHeight = 0x3056;              // EGL_HEIGHT
    /// <summary>EGL_DMA_BUF_PLANE0_FD_EXT：平面 0 的 dma_buf fd 属性键。</summary>
    public const int EglDmaBufPlane0FdExt = 0x3272;    // EGL_DMA_BUF_PLANE0_FD_EXT
    /// <summary>EGL_DMA_BUF_PLANE0_OFFSET_EXT：平面 0 字节偏移属性键。</summary>
    public const int EglDmaBufPlane0OffsetExt = 0x3273; // EGL_DMA_BUF_PLANE0_OFFSET_EXT
    /// <summary>EGL_DMA_BUF_PLANE0_PITCH_EXT：平面 0 行距（pitch）属性键。</summary>
    public const int EglDmaBufPlane0PitchExt = 0x3274; // EGL_DMA_BUF_PLANE0_PITCH_EXT
    /// <summary>EGL_DMA_BUF_PLANE0_MODIFIER_LO_EXT：平面 0 DRM modifier 低 32 位属性键。</summary>
    public const int EglDmaBufPlane0ModifierLoExt = 0x3443; // EGL_DMA_BUF_PLANE0_MODIFIER_LO_EXT
    /// <summary>EGL_DMA_BUF_PLANE0_MODIFIER_HI_EXT：平面 0 DRM modifier 高 32 位属性键。</summary>
    public const int EglDmaBufPlane0ModifierHiExt = 0x3444; // EGL_DMA_BUF_PLANE0_MODIFIER_HI_EXT
    /// <summary>EGL_LINUX_DRM_FOURCC_EXT：导入属性表的 DRM fourcc 像素格式键。</summary>
    public const int EglLinuxDrmFourccExt = 0x3271;    // EGL_LINUX_DRM_FOURCC_EXT
    /// <summary>EGL_NONE：属性表结束标记。</summary>
    public const int EglNone = 0x3038;                 // EGL_NONE
    // 注：EGL 无 "PLANE_COUNT" 键——平面数由出现的最高平面号属性推断；多平面导入须用 PLANE1_* 属性对，
    // 不得使用虚构计数键。0x3275-0x3277 是 PLANE1 的 FD/OFFSET/PITCH，modifier 键在 0x3443 起，
    // 两者相差甚远：把 modifier 键写成 0x3275/0x3276 会变成「PLANE1_FD + PLANE1_OFFSET」，
    // EGL 按双平面图像校验 fd，带 modifier 的导入恒报 EGL_BAD_ATTRIBUTE。

    // EGL dma_buf / OES 函数指针（Linux 调用，平台默认 ABI）；五参签名铁律见类 remarks。
    private static delegate* unmanaged<nint, nint, uint, nint, int*, nint> _eglCreateImageKHR;
    private static delegate* unmanaged<nint, nint, int> _eglDestroyImageKHR;
    private static delegate* unmanaged<uint, nint, void> _glEGLImageTargetTexture2DOES;
    // modifier 列表查询（EGL_EXT_image_dma_buf_import_modifiers）——诊断显示侧导入支持面。
    private static delegate* unmanaged<nint, int, int, ulong*, int*, int*, int> _eglQueryDmaBufModifiersEXT;

    private static bool _interopResolved;

    /// <summary>运行时解析互扩展函数指针（幂等；EGL 上下文须已建立）。</summary>
    private static void ResolveInterop()
    {
        if (_interopResolved) return;

        _eglCreateImageKHR = (delegate* unmanaged<nint, nint, uint, nint, int*, nint>)EglNative.ResolveProc("eglCreateImageKHR");
        _eglDestroyImageKHR = (delegate* unmanaged<nint, nint, int>)EglNative.ResolveProc("eglDestroyImageKHR");
        _glEGLImageTargetTexture2DOES = (delegate* unmanaged<uint, nint, void>)EglNative.ResolveProc("glEGLImageTargetTexture2DOES");
        _eglQueryDmaBufModifiersEXT = (delegate* unmanaged<nint, int, int, ulong*, int*, int*, int>)EglNative.ResolveProc("eglQueryDmaBufModifiersEXT");

        // 仅当确有指针解析成功才置"已解析"：eglGetProcAddress 在无当前 EGL 上下文时静默返 null。
        // 若不缓存此负结果，下次（上下文已 current）可重试解析，避免零拷贝路径被一次性误判永久禁用。
        _interopResolved = _eglCreateImageKHR != null;
    }

    /// <summary>EGL_EXT_image_dma_buf_import + glEGLImageTargetTexture2DOES 是否可用（EGL 上下文须已建立）。</summary>
    public static bool IsEglDmaBufImportAvailable()
    {
        ResolveInterop();
        return _eglCreateImageKHR != null && _glEGLImageTargetTexture2DOES != null;
    }

    /// <summary>从 dma_buf 等原生缓冲创建 EGLImage（五参契约见类 remarks；扩展未解析返回 <c>nint.Zero</c>）。</summary>
    public static unsafe nint EglCreateImageKHR(nint dpy, nint ctx, uint target, nint clientBuffer, int* attribList)
        => _eglCreateImageKHR != null ? _eglCreateImageKHR(dpy, ctx, target, clientBuffer, attribList) : nint.Zero;

    /// <summary>
    /// 查询显示侧指定 fourcc 支持的 dma_buf modifier 列表（EGL_EXT_image_dma_buf_import_modifiers）。
    /// 两段式调用：先 max=0 取数量，再取列表。externalOnly 可为 null（不需要逐 modifier 的
    /// external-only 标志）。函数未解析/查询失败返回 false。
    /// </summary>
    public static unsafe bool TryQueryDmaBufModifiers(nint display, int drmFourcc, ulong* modifiers, int* externalOnly, int maxModifiers, int* numModifiers)
        => _eglQueryDmaBufModifiersEXT != null
            && _eglQueryDmaBufModifiersEXT(display, drmFourcc, maxModifiers, modifiers, externalOnly, numModifiers) != 0;

    /// <summary>销毁 EGLImage（扩展未解析返回 0）。</summary>
    public static unsafe int EglDestroyImageKHR(nint dpy, nint image)
        => _eglDestroyImageKHR != null ? _eglDestroyImageKHR(dpy, image) : 0;

    /// <summary>把 EGLImage 绑定为当前 GL 纹理的存储（GL_TEXTURE_EXTERNAL_OES；扩展未解析时静默无操作）。</summary>
    public static unsafe void GlEGLImageTargetTexture2DOES(uint target, nint image)
    {
        if (_glEGLImageTargetTexture2DOES != null)
            _glEGLImageTargetTexture2DOES(target, image);
    }
}
