using LingFan.Media.Abstractions;
using LingFan.Media.GPUShare.Android.Egl;

namespace LingFan.Media.Renderers.OpenGLES;

// GlesShaderPipeline 的 AHardwareBuffer 零拷贝职责段（部分类，按职责拆分，编译期等价）。
// Android 硬解帧（RGBA AHB）经 EGLImage 导入为普通 GL_TEXTURE_2D 后直接采样上屏——全程不经过 CPU。
// 软帧路径在 .Textures 段；呈现编排在主文件。
internal sealed unsafe partial class GlesShaderPipeline
{
    /// <summary>
    /// 把 <c>AHardwareBuffer</c> 帧零拷贝呈现到当前 GLES 帧缓冲（不交换缓冲，由调用方 SwapBuffers）。
    /// </summary>
    /// <param name="ahbHandle">解码侧产出的 RGBA <c>AHardwareBuffer</c> 句柄（本方法不接管所有权）。</param>
    /// <param name="srcWidth">帧宽（像素，未旋转）。</param>
    /// <param name="srcHeight">帧高（像素，未旋转）。</param>
    /// <param name="dstWidth">目标画布宽（像素）。</param>
    /// <param name="dstHeight">目标画布高（像素）。</param>
    /// <param name="mode">画面适配方式。</param>
    /// <param name="eglDisplay">当前 GL 上下文所属的 EGLDisplay（EGLImage 是 display 级对象）。</param>
    /// <param name="rotationDegrees">显示旋转（0/90/180/270）。</param>
    /// <exception cref="InvalidOperationException">EGLImage 创建或纹理导入失败。</exception>
    /// <remarks>
    /// <para><b>为什么这是真零拷贝</b>：AHB 是 gralloc 分配的 GPU 内存，<c>eglCreateImageKHR</c> 只是把它
    /// 包装成 EGLImage（不复制像素），<c>glEGLImageTargetTexture2DOES</c> 再把 EGLImage 绑成纹理
    /// （同样不复制）。整个链路只有「采样」这一步真正读像素，且发生在 GPU 上。</para>
    /// <para><b>方向</b>：产帧侧（<c>AndroidAhbRgbaBridge</c>）已按「AHB 行 0 = 图像顶」写入，
    /// 本管线全屏 quad 的 uv 也是「屏幕顶 对应 v=0」，故直接采样即正立，不需要额外翻转。</para>
    /// <para><b>旋转</b>：容器元数据里的显示旋转（<see cref="VideoFrame.RotationDegrees"/>）不改像素本身，
    /// 由着色器在采样时按 <c>uRotation</c> 转置 uv；90/270 度时宽高互换。</para>
    /// <para><b>生命周期</b>：EGLImage 与临时纹理在绘制后立即释放——纹理已记录的采样命令由 GL
    /// 延迟删除语义保活，不必跨帧缓存（跨帧缓存反而会让 AHB 引用无法及时归还 gralloc）。</para>
    /// </remarks>
    internal void PresentHardwareBuffer(
        nint ahbHandle,
        int srcWidth,
        int srcHeight,
        int dstWidth,
        int dstHeight,
        AspectRatioMode mode,
        nint eglDisplay,
        int rotationDegrees)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (ahbHandle == nint.Zero)
            throw new ArgumentNullException(nameof(ahbHandle), "AHardwareBuffer 句柄不能为空。");

        EnsureInitialized();

        // EGLImage 为 display 级对象：任意同 display 的上下文都能导入，故这里直接沿用渲染器上下文的 display。
        nint eglImage = EglImageInterop.CreateImageFromHardwareBuffer(eglDisplay, ahbHandle);
        uint texture = 0;
        try
        {
            texture = EglImageInterop.CreateTextureFromEglImage(eglImage);

            // 90/270 度：显示宽高互换，目标矩形按旋转后的比例算。
            bool swapped = rotationDegrees is 90 or 270;
            int displayWidth = swapped ? srcHeight : srcWidth;
            int displayHeight = swapped ? srcWidth : srcHeight;

            ComputeScaleRects(displayWidth, displayHeight, dstWidth, dstHeight, mode,
                out int vx, out int vy, out int vw, out int vh);

            // 整帧清黑（信箱黑边靠此；Fill 时全幅覆盖，清屏无害）。
            GlesNative.glViewport(0, 0, dstWidth, dstHeight);
            GlesNative.glClearColor(0f, 0f, 0f, 1f);
            GlesNative.glClear(GlColorBufferBit);

            // GL 视口原点在左下 -> 翻转 Y 使 top-left 矩形映射到正确位置。
            GlesNative.glViewport(vx, dstHeight - vy - vh, vw, vh);
            GlesNative.glBindVertexArray(_vao);

            GlesNative.glUseProgram(_rgbProgram);
            GlesNative.glActiveTexture((uint)(GlTexture0 + 0));
            GlesNative.glBindTexture(GlTexture2D, texture);
            GlesNative.glUniform1i(_rgbUTex, 0);
            // AHB 格式为 R8G8B8A8_UNORM：采样得到的 (r,g,b) 已是显示顺序，无需 .bgra 还原。
            GlesNative.glUniform1i(_rgbUIsBgra, 0);
            GlesNative.glUniform1i(_rgbURotation, ToRotationIndex(rotationDegrees));

            GlesNative.glDrawArrays(GlTriangleStrip, 0, 4);

            // 保证 AHB 写入对下一帧 MediaCodec 复用可见（同一 AHB 可能被 gralloc 立即回收重填）。
            GlesNative.glFinish();

            // 诊断（默认关闭，LINGFAN_GLES_DIAG=1 启用）：前几帧回读中心像素，区分「画成黑」与「画对但没上屏」。
            if (ShouldDiagnoseAhbFrame())
            {
                ReadbackAhbCenterPixel(dstWidth, dstHeight, vx, vy, vw, vh, srcWidth, srcHeight, rotationDegrees);
            }
        }
        finally
        {
            if (texture != 0)
                EglImageInterop.DeleteTexture(texture);
            EglImageInterop.DestroyImage(eglDisplay, eglImage);
        }
    }

    /// <summary>把角度归一为 0..3 的顺时针 90 度步数（着色器 uniform 取值）。</summary>
    /// <param name="degrees">显示旋转角度。</param>
    /// <returns>0/1/2/3。</returns>
    private static int ToRotationIndex(int degrees) => degrees switch
    {
        90 => 1,
        180 => 2,
        270 => 3,
        _ => 0,
    };
}
