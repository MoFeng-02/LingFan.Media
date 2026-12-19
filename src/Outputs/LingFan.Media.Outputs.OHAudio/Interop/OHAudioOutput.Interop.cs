namespace LingFan.Media.Outputs.OHAudio;

// OHAudio NDK 常量与 LibraryImport 声明（部分类，由 OHAudioOutput.cs 按职责拆分，编译期等价）。
// 枚举值与函数签名对照 NDK 头文件：native_audiostream_base.h / native_audiostreambuilder.h / native_audiorenderer.h。
internal sealed unsafe partial class OHAudioOutput
{
    // OH_AudioStream_Result
    private const int OhAudioOk = 0;
    // OH_AudioStream_Type
    private const int StreamTypeRenderer = 1;
    // OH_AudioStream_EncodingType
    private const int EncodingTypeRaw = 0;
    // OH_AudioStream_LatencyMode
    private const int LatencyModeNormal = 0;
    // OH_AudioStream_SampleFormat
    private const int SampleFormatS16LE = 1;
    // OH_AudioStream_LatencyType
    private const int LatencyTypeAll = 0;
    // clockid_t
    private const int ClockMonotonic = 1;
    // OH_AudioData_Callback_Result（写入回调返回 VALID 表示填充的整段缓冲有效）
    private const int AudioDataCallbackResultValid = 0;

    [LibraryImport("libohaudio.so")]
    private static partial int OH_AudioStreamBuilder_Create(out IntPtr builder, int type);

    [LibraryImport("libohaudio.so")]
    private static partial int OH_AudioStreamBuilder_Destroy(IntPtr builder);

    [LibraryImport("libohaudio.so")]
    private static partial int OH_AudioStreamBuilder_SetSamplingRate(IntPtr builder, int rate);

    [LibraryImport("libohaudio.so")]
    private static partial int OH_AudioStreamBuilder_SetChannelCount(IntPtr builder, int channelCount);

    [LibraryImport("libohaudio.so")]
    private static partial int OH_AudioStreamBuilder_SetChannelLayout(IntPtr builder, ulong channelLayout);

    [LibraryImport("libohaudio.so")]
    private static partial int OH_AudioStreamBuilder_SetSampleFormat(IntPtr builder, int format);

    [LibraryImport("libohaudio.so")]
    private static partial int OH_AudioStreamBuilder_SetEncodingType(IntPtr builder, int encodingType);

    [LibraryImport("libohaudio.so")]
    private static partial int OH_AudioStreamBuilder_SetLatencyMode(IntPtr builder, int latencyMode);

    [LibraryImport("libohaudio.so")]
    private static partial int OH_AudioStreamBuilder_SetRendererWriteDataCallback(IntPtr builder, IntPtr callback, IntPtr userData);

    [LibraryImport("libohaudio.so")]
    private static partial int OH_AudioStreamBuilder_GenerateRenderer(IntPtr builder, out IntPtr renderer);

    [LibraryImport("libohaudio.so")]
    private static partial int OH_AudioRenderer_Start(IntPtr renderer);

    [LibraryImport("libohaudio.so")]
    private static partial int OH_AudioRenderer_Pause(IntPtr renderer);

    [LibraryImport("libohaudio.so")]
    private static partial int OH_AudioRenderer_Stop(IntPtr renderer);

    [LibraryImport("libohaudio.so")]
    private static partial int OH_AudioRenderer_Release(IntPtr renderer);

    [LibraryImport("libohaudio.so")]
    private static partial int OH_AudioRenderer_GetTimestamp(IntPtr renderer, int clockId, out long framePosition, out long timestamp);

    [LibraryImport("libohaudio.so")]
    private static partial int OH_AudioRenderer_GetUnderflowCount(IntPtr renderer, out uint count);

    [LibraryImport("libohaudio.so")]
    private static partial int OH_AudioRenderer_GetLatency(IntPtr renderer, int type, out int latencyMs);
}
