namespace LingFan.Media.Backends.MediaFoundation;

/// <summary>
/// MediaFoundation 后端配置选项。
/// </summary>
/// <remarks>
/// MediaFoundation 后端仅 Windows 可用，其他平台运行时检测后抛 PlatformNotSupportedException。
/// </remarks>
public sealed class MediaFoundationOptions
{
    /// <summary>是否启用硬件解码（默认 true）。关闭后 MF 后端全程软件解码：SourceReader 不挂 D3D 管理器、解码器不启用 DXVA。</summary>
    public bool EnableHardwareDecoding { get; set; } = true;

    /// <summary>是否启用 DXVA 硬件加速视频解码（默认 true）。与 <see cref="EnableHardwareDecoding"/> 同时为 true 才启用 DXVA。</summary>
    public bool EnableDxva { get; set; } = true;

    /// <summary>
    /// 是否允许 SourceReader 进入「解封装 + 解码一体」模式（默认 <see langword="true"/>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 为 <see langword="true"/> 时，MFDemuxer 把视频流输出类型协商为 NV12，SourceReader 内部完成解码，
    /// <c>MFVideoDecoder</c> 退化为直通——少一次 MFT 往返，是默认的高效路径。
    /// </para>
    /// <para>
    /// 为 <see langword="false"/> 时跳过协商，视频流输出压缩裸流，
    /// 走「<c>MFVideoDecoder</c> 自管 MFT + 自行 SET_D3D_MANAGER」路径。
    /// 诊断开关，非性能开关；日常播放保持默认 <see langword="true"/>。
    /// </para>
    /// </remarks>
    public bool EnableReaderDecodeFusion { get; set; } = true;
}
