using System.Runtime.InteropServices;

namespace LingFan.Media.Apple.Shared;

/// <summary>
/// AppleRuntime 的 AudioToolbox（音频组件/格式/转换器） 绑定分部。全量绑定约定（库名重定向/ABI/所有权）见 AppleMedia.cs 类头。
/// </summary>
public static unsafe partial class AppleRuntime
{
    /// <summary>AudioToolbox 音频组件描述（AudioComponentDescription：5xu32 = 20 字节）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct AudioComponentDescription
    {
        /// <summary>组件类型（'adec' 解码 / 'aenc' 编码 / 'aufc' 转换等 FourCC）。</summary>
        public uint componentType;
        /// <summary>组件子类型（编解码器格式 FourCC，如 'aac '）。</summary>
        public uint componentSubType;
        /// <summary>厂商（0=任意）。</summary>
        public uint componentManufacturer;
        /// <summary>组件标志（0）。</summary>
        public uint componentFlags;
        /// <summary>标志掩码（0=不过滤）。</summary>
        public uint componentFlagsMask;
    }

    /// <summary>AudioToolbox：<c>AudioComponentFindNext</c>——按描述枚举音频组件（prev=Zero 从头；返回 Zero 枚举完）。</summary>
    /// <param name="prev">上一组件（Zero=首个）。</param>
    /// <param name="desc">匹配描述（componentType 必填，其余 0=任意）。</param>
    /// <returns>AudioComponent（借入，不释放）。</returns>
    [LibraryImport("AudioToolbox", EntryPoint = "AudioComponentFindNext")]
    public static partial nint AudioComponentFindNext(nint prev, in AudioComponentDescription desc);

    /// <summary>AudioToolbox：<c>AudioComponentGetDescription</c>——取组件描述。</summary>
    /// <param name="component">AudioComponent。</param>
    /// <param name="desc">输出描述。</param>
    /// <returns>OSStatus（0=成功）。</returns>
    [LibraryImport("AudioToolbox", EntryPoint = "AudioComponentGetDescription")]
    public static partial int AudioComponentGetDescription(nint component, out AudioComponentDescription desc);

    /// <summary>AudioToolbox：<c>AudioComponentInstanceNew</c>——实例化音频组件（+1 实例，须以 <see cref="AudioComponentInstanceDispose"/> 释放）。</summary>
    /// <param name="component">AudioComponent（<see cref="AudioComponentFindNext"/> 返回的借入引用）。</param>
    /// <param name="outInstance">输出 AudioComponentInstance。</param>
    /// <returns>OSStatus（0=成功）。</returns>
    [LibraryImport("AudioToolbox", EntryPoint = "AudioComponentInstanceNew")]
    public static partial int AudioComponentInstanceNew(nint component, out nint outInstance);

    /// <summary>AudioToolbox：<c>AudioComponentInstanceDispose</c>——销毁音频组件实例（与 <see cref="AudioComponentInstanceNew"/> 配对）。</summary>
    /// <param name="instance">AudioComponentInstance。</param>
    /// <returns>OSStatus（0=成功）。</returns>
    [LibraryImport("AudioToolbox", EntryPoint = "AudioComponentInstanceDispose")]
    public static partial int AudioComponentInstanceDispose(nint instance);

    /// <summary>AudioToolbox 音频流基本描述（ASBD）：40 字节（mSampleRate f64 + 5xu32 + mReserved u32）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct AudioStreamBasicDescription
    {
        /// <summary>采样率（Hz）。</summary>
        public double mSampleRate;
        /// <summary>格式 ID（kAudioFormat* FourCharCode）。</summary>
        public uint mFormatID;
        /// <summary>格式标志（kAudioFormatFlag* 位组合）。</summary>
        public uint mFormatFlags;
        /// <summary>每包字节数（CBR  PCM 等于 mBytesPerFrame）。</summary>
        public uint mBytesPerPacket;
        /// <summary>每帧（样本帧）数/包（PCM 恒 1）。</summary>
        public uint mFramesPerPacket;
        /// <summary>每样本帧字节数（声道数 x 每样本字节）。</summary>
        public uint mBytesPerFrame;
        /// <summary>每帧声道数。</summary>
        public uint mChannelsPerFrame;
        /// <summary>每声道位数。</summary>
        public uint mBitsPerChannel;
        /// <summary>保留（置 0）。</summary>
        public uint mReserved;
    }

    /// <summary>AudioToolbox 音频缓冲：mNumberChannels u32 + mDataByteSize u32 + mData nint。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct AudioBuffer
    {
        /// <summary>本缓冲声道数（交错时为总声道数）。</summary>
        public uint mNumberChannels;
        /// <summary>数据字节数。</summary>
        public uint mDataByteSize;
        /// <summary>PCM 数据指针。</summary>
        public nint mData;
    }

    /// <summary>AudioToolbox 音频缓冲列表：mNumberBuffers u32 + mBuffers[1]（变长数组首元素，多缓冲时按原生布局追加）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct AudioBufferList
    {
        /// <summary>缓冲个数。</summary>
        public uint mNumberBuffers;
        /// <summary>首个缓冲（交错 PCM 单缓冲即全部）。</summary>
        public AudioBuffer mBuffers;
    }

    /// <summary>AudioToolbox AudioUnit 渲染回调结构：函数指针 + refCon（各 8 字节）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct AURenderCallbackStruct
    {
        /// <summary>AURenderCallback 函数指针（AURenderCallback 签名：OSStatus (*)(void *inRefCon, AudioUnitRenderActionFlags *ioActionFlags, const AudioTimeStamp *inTimeStamp, UInt32 inBusNumber, UInt32 inNumberFrames, AudioBufferList *ioData)）。</summary>
        public nint inputProc;
        /// <summary>回调用户数据（void*）。</summary>
        public nint inputProcRefCon;
    }

    /// <summary>VBR 音频（AAC 等）每包描述：mStartOffset SInt64 + mVariableFramesInPacket u32 + mDataByteSize u32 = 16 字节。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct AudioStreamPacketDescription
    {
        /// <summary>包数据在输入缓冲中的起始偏移。</summary>
        public long mStartOffset;
        /// <summary>包内帧数（0 表示按输出格式默认）。</summary>
        public uint mVariableFramesInPacket;
        /// <summary>包字节数。</summary>
        public uint mDataByteSize;
    }

    /// <summary>音频格式：线性 PCM（FourCharCode 'lpcm'）。</summary>
    public const uint kAudioFormatLinearPCM = 0x6C70636Du; // 'lpcm'
    /// <summary>音频格式：AAC（FourCharCode 'aac '）。</summary>
    public const uint kAudioFormatAAC = 0x61616320u;       // 'aac ' = kAudioFormatMPEG4AAC（官方 CoreAudioBaseTypes.h 同值）

    /// <summary>kAudioFormatMPEG4AAC 别名（与 kAudioFormatAAC 同值 'aac '，官方头文件口径）。</summary>
    public const uint kAudioFormatMPEG4AAC = kAudioFormatAAC;

    /// <summary>MPEG-4 Audio Object Type：AAC-LC（kMPEG4AudioObjectID_AAC_LC，输入 ASBD mFormatFlags 用）。</summary>
    public const uint kMPEG4Object_AAC_LC = 2;
    /// <summary>ASBD 标志：样本为浮点。</summary>
    public const uint kAudioFormatFlagIsFloat = 0x00000001u;
    /// <summary>ASBD 标志：样本为有符号整数。</summary>
    public const uint kAudioFormatFlagIsSignedInteger = 0x00000002u;
    /// <summary>ASBD 标志：样本紧凑 packed（无高位填充）。</summary>
    public const uint kAudioFormatFlagIsPacked = 0x00000008u;
    /// <summary>ASBD 标志：本机字节序。</summary>
    public const uint kAudioFormatFlagNativeEndian = 0x00000010u;

    /// <summary>AudioToolbox：<c>AudioConverterNew</c>——按输入/输出 ASBD 创建音频转换器（+1，Dispose 配对）。</summary>
    [LibraryImport("AudioToolbox", EntryPoint = "AudioConverterNew")]
    public static partial int AudioConverterNew(
        in AudioStreamBasicDescription inASBD, in AudioStreamBasicDescription outASBD, out nint converter);

    /// <summary>AudioToolbox：<c>AudioConverterDispose</c>——销毁音频转换器（与 New 配对）。</summary>
    [LibraryImport("AudioToolbox", EntryPoint = "AudioConverterDispose")]
    public static partial int AudioConverterDispose(nint converter);

    /// <summary>AudioToolbox：<c>AudioConverterReset</c>——冲刷转换器内部缓冲（源流不连续/seek 后必须调用）。</summary>
    /// <param name="converter">AudioConverterRef。</param>
    /// <returns>OSStatus（0=成功）。</returns>
    [LibraryImport("AudioToolbox", EntryPoint = "AudioConverterReset")]
    public static partial int AudioConverterReset(nint converter);

    /// <summary>AudioToolbox：<c>AudioConverterFillComplexBuffer</c>——拉取转换后 PCM（inputProc 为 AudioConverterComplexInputDataProc：OSStatus (*)(converter, *ioNumberDataPackets, *ioData(AudioBufferList), **outDataPacketDescription, userData)，以 delegate* unmanaged 经 nint 传入）。</summary>
    [LibraryImport("AudioToolbox", EntryPoint = "AudioConverterFillComplexBuffer")]
    public static partial int AudioConverterFillComplexBuffer(
        nint converter,
        nint inputProc, // AudioConverterComplexInputDataProc
        nint inputProcUserData,
        ref int ioOutputDataPacketSize,
        nint outBufferList, // AudioBufferList*
        nint outParsingError);

    /// <summary>AudioToolbox：<c>AudioConverterSetProperty</c>——设置转换器属性（如 magic cookie）。</summary>
    [LibraryImport("AudioToolbox", EntryPoint = "AudioConverterSetProperty")]
    public static partial int AudioConverterSetProperty(
        nint converter, uint propertyID, uint propertySize, nint propertyData);

    /// <summary>转换器属性：kAudioConverterDecompressionMagicCookie = 'dmgc'（AAC/MP3 解码所需的 AudioSpecificConfig / 私有配置；取值以官方头文件为准）。</summary>
    public const uint kAudioConverterDecompressionMagicCookie = 0x646D6763u; // 'dmgc'

    /// <summary>音频格式：MPEG Layer 3（FourCharCode '.mp3'）。</summary>
    public const uint kAudioFormatMPEGLayer3 = 0x2E6D7033u; // '.mp3'

    /// <summary>AudioToolbox：<c>AudioUnitSetProperty</c>——设置 AudioUnit 属性（inData 指向属性值，inDataSize 为其字节数）。</summary>
    /// <param name="unit">AudioUnit。</param>
    /// <param name="propertyId">属性 ID（kAudioUnitProperty_*）。</param>
    /// <param name="scope">作用域（kAudioUnitScope_*）。</param>
    /// <param name="element">元素（总线）索引。</param>
    /// <param name="data">属性值指针（如 AudioStreamBasicDescription* 或 AURenderCallbackStruct*）。</param>
    /// <param name="dataSize">属性值字节数。</param>
    /// <returns>OSStatus（0=成功）。</returns>
    [LibraryImport("AudioToolbox", EntryPoint = "AudioUnitSetProperty")]
    public static partial int AudioUnitSetProperty(
        nint unit, uint propertyId, uint scope, uint element, nint data, uint dataSize);

    /// <summary>AudioToolbox：<c>AudioUnitGetProperty</c>——读取 AudioUnit 属性（ioDataSize 入参为缓冲容量、出参为实际字节数）。</summary>
    /// <param name="unit">AudioUnit。</param>
    /// <param name="propertyId">属性 ID（kAudioUnitProperty_*）。</param>
    /// <param name="scope">作用域（kAudioUnitScope_*）。</param>
    /// <param name="element">元素（总线）索引。</param>
    /// <param name="data">输出缓冲指针。</param>
    /// <param name="ioDataSize">入参容量 / 出参实际字节数。</param>
    /// <returns>OSStatus（0=成功）。</returns>
    [LibraryImport("AudioToolbox", EntryPoint = "AudioUnitGetProperty")]
    public static partial int AudioUnitGetProperty(
        nint unit, uint propertyId, uint scope, uint element, nint data, ref uint ioDataSize);

    /// <summary>AudioToolbox：<c>AudioUnitInitialize</c>——初始化 AudioUnit（分配资源并准备渲染）。</summary>
    /// <param name="unit">AudioUnit。</param>
    /// <returns>OSStatus（0=成功）。</returns>
    [LibraryImport("AudioToolbox", EntryPoint = "AudioUnitInitialize")]
    public static partial int AudioUnitInitialize(nint unit);

    /// <summary>AudioToolbox：<c>AudioUnitUninitialize</c>——反初始化 AudioUnit（释放其内部资源）。</summary>
    /// <param name="unit">AudioUnit。</param>
    /// <returns>OSStatus（0=成功）。</returns>
    [LibraryImport("AudioToolbox", EntryPoint = "AudioUnitUninitialize")]
    public static partial int AudioUnitUninitialize(nint unit);

    /// <summary>AudioToolbox：<c>AudioOutputUnitStart</c>——启动输出 AudioUnit 的渲染。</summary>
    /// <param name="unit">AudioUnit。</param>
    /// <returns>OSStatus（0=成功）。</returns>
    [LibraryImport("AudioToolbox", EntryPoint = "AudioOutputUnitStart")]
    public static partial int AudioOutputUnitStart(nint unit);

    /// <summary>AudioToolbox：<c>AudioOutputUnitStop</c>——停止输出 AudioUnit 的渲染。</summary>
    /// <param name="unit">AudioUnit。</param>
    /// <returns>OSStatus（0=成功）。</returns>
    [LibraryImport("AudioToolbox", EntryPoint = "AudioOutputUnitStop")]
    public static partial int AudioOutputUnitStop(nint unit);
}
