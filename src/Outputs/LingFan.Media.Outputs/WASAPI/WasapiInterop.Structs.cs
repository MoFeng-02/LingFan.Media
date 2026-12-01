

namespace LingFan.Media.Outputs.Wasapi;

// WASAPI 结构体声明段（WAVEFORMATEX/WAVEFORMATEXTENSIBLE/AudioClientProperties），与 WasapiInterop.cs 同命名空间的顶层结构体集合，按职责拆分，编译期等价。
internal struct WAVEFORMATEX
{
    public ushort wFormatTag;
    public ushort nChannels;
    public uint nSamplesPerSec;
    public uint nAvgBytesPerSec;
    public ushort nBlockAlign;
    public ushort wBitsPerSample;
    public ushort cbSize;
}

/// <summary>
/// WAVEFORMATEXTENSIBLE 结构体，扩展格式（支持多声道和子格式标识）。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct WAVEFORMATEXTENSIBLE
{
    public WAVEFORMATEX Format;
    public ushort wValidBitsPerSample;
    public uint dwChannelMask;
    public Guid SubFormat;
}

// COM vtable 调用（AOT 兼容：纯 P/Invoke + 委托封送，不使用 [ComImport]/RCW）
// WASAPI 接口 vtable 布局：IUnknown(0=QueryInterface, 1=AddRef, 2=Release) + 接口方法(3+)
// 每个委托首个参数为 COM 对象指针（this），调用时由 ComVTable.Get 从 vtable 槽位读取函数指针。
// 所有 HRESULT 均 PreserveSig 返回，由调用方用 Marshal.ThrowExceptionForHR 处理（与原始 [ComImport] 行为一致）。

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int IMMDeviceEnumerator_GetDefaultAudioEndpoint(IntPtr self, int dataFlow, int role, out IntPtr endpoint);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int IMMDevice_Activate(IntPtr self, ref Guid iid, int dwClsCtx, IntPtr pActivationParams, out IntPtr ppInterface);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int IAudioClient_Initialize(IntPtr self, int shareMode, int streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pWaveFormat, ref Guid pAudioSessionGuid);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int IAudioClient_GetBufferSize(IntPtr self, out uint pNumBufferFrames);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int IAudioClient_GetStreamLatency(IntPtr self, out long pLatency);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int IAudioClient_GetCurrentPadding(IntPtr self, out uint pNumPaddingFrames);

/// <summary>
/// IAudioClient::IsFormatSupported — 查询设备是否支持指定格式。
/// </summary>
/// <param name="self">COM 对象指针。</param>
/// <param name="shareMode">共享/独占模式。</param>
/// <param name="pFormat">请求的格式（WAVEFORMATEX*）。</param>
/// <param name="ppClosestMatch">最接近格式输出指针（共享模式可传非 NULL 接收最接近格式，传 NULL 则不分配；
/// 独占模式必须传 IntPtr.Zero/NULL）。</param>
/// <returns>S_OK=完全支持；S_FALSE=不完全支持但返回最接近格式；AUDCLNT_E_UNSUPPORTED_FORMAT=不支持。</returns>
/// <remarks>
/// ppClosestMatch 按值传 <c>IntPtr</c> 而非 <c>out</c>：
/// 1) <c>out</c> 总是传递非 NULL 指针，违反独占模式 ppClosestMatch 必须为 NULL 的 API 约定；
/// 2) 共享模式返回 S_FALSE 时 WASAPI 通过非 NULL 的 ppClosestMatch 分配 CoTaskMem 内存，
/// 丢弃该指针将无法释放->内存泄漏。传 IntPtr.Zero 则 WASAPI 不分配内存。
/// </remarks>
[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int IAudioClient_IsFormatSupported(IntPtr self, int shareMode, IntPtr pFormat, IntPtr ppClosestMatch);

/// <summary>
/// IAudioClient::GetMixFormat — 获取音频引擎的混音格式（共享模式设备原生格式）。
/// </summary>
/// <param name="self">COM 对象指针。</param>
/// <param name="pDeviceFormat">返回的 WAVEFORMATEX*（由 CoTaskMemAlloc 分配，调用方负责 CoTaskMemFree）。</param>
[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int IAudioClient_GetMixFormat(IntPtr self, out IntPtr pDeviceFormat);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int IAudioClient_Start(IntPtr self);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int IAudioClient_Stop(IntPtr self);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int IUnknown_QueryInterface(IntPtr self, ref Guid iid, out IntPtr ppv);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int IUnknown_Release(IntPtr self);

/// <summary>IAudioClient2::SetClientProperties — 设置音频会话分类（audioclient.h AudioClientProperties）。
/// 必须在 IAudioClient::Initialize 之前调用。cbSize 取 Marshal.SizeOf 的本结构非托管大小。</summary>
[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int IAudioClient2_SetClientProperties(IntPtr self, ref AudioClientProperties pProperties);

/// <summary>IAudioClient2.SetClientProperties 的属性结构（audioclient.h AudioClientProperties）。
/// <para>官方布局（Win8.1+，16 字节，字段顺序不可变）：
/// <c>UINT32 cbSize; BOOL bIsOffload; AUDIO_STREAM_CATEGORY eCategory; AUDCLNT_STREAMOPTIONS Options;</c></para>
/// <para><b>bIsOffload（BOOL，偏移 4）不可省略</b>：漏掉它会使字段整体错位一格——
/// <c>eCategory</c> 被原生读作 <c>bIsOffload</c>（误申请硬件卸载流），会话分类实际不生效。
/// 普通声卡不支持 offload，且 Win10 起 offload 流必须配合 <c>AUDCLNT_STREAMFLAGS_EVENTCALLBACK</c>，
/// 误申请 offload 会使 SetClientProperties 在原生侧触发访问违规。</para>
/// <para>顺序布局，成员全部 blittable（UINT32 / int / int 枚举 / int），AOT 友好。
/// BOOL 用 <see cref="int"/> 表达（0 = FALSE），<b>不得改成 bool</b>——那会引入非 blittable 封送。</para></summary>
[StructLayout(LayoutKind.Sequential)]
internal struct AudioClientProperties
{
    /// <summary>本结构大小（Marshal.SizeOf = 16）。API 据此判断结构体版本。</summary>
    public uint cbSize;
    /// <summary>BOOL：音频流是否为硬件卸载（offload）流。<b>本库必须为 0（FALSE）</b>——走常规共享模式渲染；
    /// 置 TRUE 会切到 offload 路径，多数声卡不支持且要求事件驱动，导致原生崩溃。</summary>
    public int bIsOffload;
    /// <summary>会话分类（AudioClientCategory）。</summary>
    public AudioClientCategory eCategory;
    /// <summary>流式选项（AUDCLNT_STREAMOPTIONS）；0 = AUDCLNT_STREAMOPTIONS_NONE。Win8.1+ 支持。</summary>
    public int eStreamOptions;
}

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int IAudioClient_Reset(IntPtr self);

/// <summary>
/// IAudioClient::SetEventHandle — 注册事件句柄（事件驱动模式）。
/// Initialize 时设置 AUDCLNT_STREAMFLAGS_EVENTCALLBACK 后必须调用此方法注册事件。
/// </summary>
/// <param name="self">COM 对象指针。</param>
/// <param name="eventHandle">事件句柄（由 CreateEvent 创建，AutoReset）。</param>
[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int IAudioClient_SetEventHandle(IntPtr self, IntPtr eventHandle);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int IAudioClient_GetService(IntPtr self, ref Guid riid, out IntPtr ppv);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int IAudioRenderClient_GetBuffer(IntPtr self, uint numFramesRequested, out IntPtr pData);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int IAudioRenderClient_ReleaseBuffer(IntPtr self, uint numFramesWritten, int dwFlags);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int ISimpleAudioVolume_SetMasterVolume(IntPtr self, float fLevel, ref Guid EventContext);

/// <summary>
/// IAudioClock::GetFrequency（audioclient.h:1366，IUnknown 之后相对槽 0）。
/// <para>
/// <see cref="IAudioClock_GetPosition"/> 返回的 pu64DevicePosition
/// 单位由设备定义，<b>不是</b>「已播放帧数」。官方换算是
/// <c>秒 = position / frequency</c>，两者单位必须成对使用。
/// 共享模式下 frequency 通常等于 <c>nSamplesPerSec * nBlockAlign</c>（即字节/秒），
/// 此时 position 是字节数——若误除以采样率，结果会偏大 nBlockAlign 倍（F32 立体声即 8 倍）。
/// </para>
/// </summary>
[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int IAudioClock_GetFrequency(IntPtr self, out ulong pu64Frequency);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int IAudioClock_GetPosition(IntPtr self, out ulong pu64DevicePosition, out ulong pu64QPCPosition);

// COM vtable 槽位读取统一走 LingFan.Media.Interop.ComVTable（相对槽位约定：绝对槽位 = 3 + slotIndex）。
