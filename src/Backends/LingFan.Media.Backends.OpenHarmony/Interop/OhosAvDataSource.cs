namespace LingFan.Media.Backends.OpenHarmony.Interop;

/// <summary>
/// 用户自定义数据源结构（OH_AVDataSource，布局来自 NDK native_avcodec_base.h）：
/// int64 size + 函数指针 readAt。readAt 签名为
/// int32 (OH_AVBuffer* data, int32 length, int64 pos)，返回实际读取字节数。
/// </summary>
/// <remarks>
/// 结构与其 readAt 委托的原生内存必须在 OH_AVSource 存活期间保持有效
/// （NDK 明文要求 dataSource 生命周期与 source 一致），由桥接类钉扎并在销毁时释放。
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
internal struct OhosAvDataSource
{
    /// <summary>数据源总字节数（0 会导致创建失败）。</summary>
    public long Size;

    /// <summary>读取回调函数指针（Cdecl）。</summary>
    public nint ReadAt;
}

/// <summary>
/// 带 userData 的数据源结构（OH_AVDataSourceExt，API 20+）。readAt 签名多一个 void* userData 尾参。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct OhosAvDataSourceExt
{
    /// <summary>数据源总字节数（0 会导致创建失败）。</summary>
    public long Size;

    /// <summary>读取回调函数指针（Cdecl，带 userData）。</summary>
    public nint ReadAt;
}