namespace LingFan.Media.Backends.OpenHarmony.Interop;

/// <summary>
/// 媒体基础对象绑定：OH_AVFormat（键值格式）、OH_AVBuffer（共享内存缓冲）、OH_AVMemory（旧式缓冲）。
/// 声明按 OpenHarmony NDK native_avformat.h / native_avbuffer.h / native_avmemory.h 手写。
/// </summary>
/// <remarks>
/// AOT 兼容：[LibraryImport] 源生成封送，零反射。句柄一律 nint（不透明指针）。
/// 仅应在 OpenHarmony 运行时调用；平台门控由上层负责。
/// </remarks>
internal static partial class OhosMediaCore
{
    // ---- OH_AVFormat（libnative_media_core.so）----

    /// <summary>创建空格式对象。失败返回 Zero。</summary>
    /// <returns>格式对象指针。</returns>
    [LibraryImport(OhosLibraries.MediaCore)]
    internal static partial nint OH_AVFormat_Create();

    /// <summary>创建视频格式（预置 MIME 与宽高）。</summary>
    /// <param name="mime">编解码 MIME（ANSI）。</param>
    /// <param name="width">视频宽度（像素）。</param>
    /// <param name="height">视频高度（像素）。</param>
    /// <returns>格式对象指针；失败返回 Zero。</returns>
    [LibraryImport(OhosLibraries.MediaCore, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint OH_AVFormat_CreateVideoFormat(string mime, int width, int height);

    /// <summary>创建音频格式（预置 MIME、采样率与声道数）。</summary>
    /// <param name="mime">编解码 MIME（ANSI）。</param>
    /// <param name="sampleRate">采样率（Hz）。</param>
    /// <param name="channelCount">声道数。</param>
    /// <returns>格式对象指针；失败返回 Zero。</returns>
    [LibraryImport(OhosLibraries.MediaCore, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint OH_AVFormat_CreateAudioFormat(string mime, int sampleRate, int channelCount);

    /// <summary>销毁格式对象。</summary>
    /// <param name="format">格式对象指针。</param>
    [LibraryImport(OhosLibraries.MediaCore)]
    internal static partial void OH_AVFormat_Destroy(nint format);

    /// <summary>写入 int32 键值。</summary>
    /// <param name="format">格式对象指针。</param>
    /// <param name="key">键名（ANSI）。</param>
    /// <param name="value">值。</param>
    /// <returns>是否成功。</returns>
    [LibraryImport(OhosLibraries.MediaCore, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool OH_AVFormat_SetIntValue(nint format, string key, int value);

    /// <summary>写入 int64 键值。</summary>
    /// <param name="format">格式对象指针。</param>
    /// <param name="key">键名（ANSI）。</param>
    /// <param name="value">值。</param>
    /// <returns>是否成功。</returns>
    [LibraryImport(OhosLibraries.MediaCore, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool OH_AVFormat_SetLongValue(nint format, string key, long value);

    /// <summary>写入 double 键值。</summary>
    /// <param name="format">格式对象指针。</param>
    /// <param name="key">键名（ANSI）。</param>
    /// <param name="value">值。</param>
    /// <returns>是否成功。</returns>
    [LibraryImport(OhosLibraries.MediaCore, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool OH_AVFormat_SetDoubleValue(nint format, string key, double value);

    /// <summary>写入字节缓冲键值（如 CODEC_CONFIG）。</summary>
    /// <param name="format">格式对象指针。</param>
    /// <param name="key">键名（ANSI）。</param>
    /// <param name="addr">数据首地址。</param>
    /// <param name="size">字节数。</param>
    /// <returns>是否成功。</returns>
    [LibraryImport(OhosLibraries.MediaCore, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool OH_AVFormat_SetBuffer(nint format, string key, in byte addr, nuint size);

    /// <summary>读取 int32 键值。</summary>
    /// <param name="format">格式对象指针。</param>
    /// <param name="key">键名（ANSI）。</param>
    /// <param name="value">输出值。</param>
    /// <returns>键存在且读取成功时为 true。</returns>
    [LibraryImport(OhosLibraries.MediaCore, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool OH_AVFormat_GetIntValue(nint format, string key, out int value);

    /// <summary>读取 int64 键值。</summary>
    /// <param name="format">格式对象指针。</param>
    /// <param name="key">键名（ANSI）。</param>
    /// <param name="value">输出值。</param>
    /// <returns>键存在且读取成功时为 true。</returns>
    [LibraryImport(OhosLibraries.MediaCore, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool OH_AVFormat_GetLongValue(nint format, string key, out long value);

    /// <summary>读取 double 键值。</summary>
    /// <param name="format">格式对象指针。</param>
    /// <param name="key">键名（ANSI）。</param>
    /// <param name="value">输出值。</param>
    /// <returns>键存在且读取成功时为 true。</returns>
    [LibraryImport(OhosLibraries.MediaCore, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool OH_AVFormat_GetDoubleValue(nint format, string key, out double value);

    /// <summary>读取字符串键值（返回原生内部指针，调用方不得释放）。</summary>
    /// <param name="format">格式对象指针。</param>
    /// <param name="key">键名（ANSI）。</param>
    /// <param name="value">输出字符串指针。</param>
    /// <returns>键存在且读取成功时为 true。</returns>
    [LibraryImport(OhosLibraries.MediaCore, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool OH_AVFormat_GetStringValue(nint format, string key, out nint value);

    /// <summary>读取字节缓冲键值（addr 指向格式对象内部存储，随对象销毁失效）。</summary>
    /// <param name="format">格式对象指针。</param>
    /// <param name="key">键名（ANSI）。</param>
    /// <param name="addr">输出数据首地址。</param>
    /// <param name="size">输出字节数。</param>
    /// <returns>键存在且读取成功时为 true。</returns>
    [LibraryImport(OhosLibraries.MediaCore, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool OH_AVFormat_GetBuffer(nint format, string key, out nint addr, out nuint size);

    // ---- OH_AVBuffer（libnative_media_core.so）----

    /// <summary>创建指定容量的共享内存缓冲。</summary>
    /// <param name="capacity">容量（字节）。</param>
    /// <returns>缓冲指针；失败返回 Zero。</returns>
    [LibraryImport(OhosLibraries.MediaCore)]
    internal static partial nint OH_AVBuffer_Create(int capacity);

    /// <summary>销毁缓冲。</summary>
    /// <param name="buffer">缓冲指针。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.MediaCore)]
    internal static partial OhosAvErrCode OH_AVBuffer_Destroy(nint buffer);

    /// <summary>取缓冲数据首地址。</summary>
    /// <param name="buffer">缓冲指针。</param>
    /// <returns>数据首地址；无效缓冲返回 Zero。</returns>
    [LibraryImport(OhosLibraries.MediaCore)]
    internal static partial nint OH_AVBuffer_GetAddr(nint buffer);

    /// <summary>取缓冲容量。</summary>
    /// <param name="buffer">缓冲指针。</param>
    /// <returns>容量（字节）。</returns>
    [LibraryImport(OhosLibraries.MediaCore)]
    internal static partial int OH_AVBuffer_GetCapacity(nint buffer);

    /// <summary>读取缓冲属性（pts/size/offset/flags）。</summary>
    /// <param name="buffer">缓冲指针。</param>
    /// <param name="attr">输出属性。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.MediaCore)]
    internal static partial OhosAvErrCode OH_AVBuffer_GetBufferAttr(nint buffer, out OhosAvBufferAttr attr);

    /// <summary>取缓冲级参数格式（输出帧的 BUFFER_DURATION 等；调用方负责销毁）。</summary>
    /// <param name="buffer">缓冲指针。</param>
    /// <returns>格式对象指针；无参数返回 Zero。</returns>
    [LibraryImport(OhosLibraries.MediaCore)]
    internal static partial nint OH_AVBuffer_GetParameter(nint buffer);

    /// <summary>写入缓冲属性（输入包提交前设置 pts/size/flags）。</summary>
    /// <param name="buffer">缓冲指针。</param>
    /// <param name="attr">属性。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.MediaCore)]
    internal static partial OhosAvErrCode OH_AVBuffer_SetBufferAttr(nint buffer, in OhosAvBufferAttr attr);

    /// <summary>写入缓冲级参数（如 BUFFER_DURATION，随输入包透传帧时长）。</summary>
    /// <param name="buffer">缓冲指针。</param>
    /// <param name="format">参数格式对象。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.MediaCore)]
    internal static partial OhosAvErrCode OH_AVBuffer_SetParameter(nint buffer, nint format);

    // ---- OH_AVMemory（libnative_media_core.so，解封装读样旧接口仍用）----

    /// <summary>创建旧式共享内存对象。</summary>
    /// <param name="size">容量（字节）。</param>
    /// <returns>内存对象指针；失败返回 Zero。</returns>
    [LibraryImport(OhosLibraries.MediaCore)]
    internal static partial nint OH_AVMemory_Create(int size);

    /// <summary>取旧式内存对象数据首地址。</summary>
    /// <param name="mem">内存对象指针。</param>
    /// <returns>数据首地址。</returns>
    [LibraryImport(OhosLibraries.MediaCore)]
    internal static partial nint OH_AVMemory_GetAddr(nint mem);

    /// <summary>销毁旧式内存对象。</summary>
    /// <param name="mem">内存对象指针。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.MediaCore)]
    internal static partial OhosAvErrCode OH_AVMemory_Destroy(nint mem);
}
