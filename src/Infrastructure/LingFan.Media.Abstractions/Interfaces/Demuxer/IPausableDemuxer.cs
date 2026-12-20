namespace LingFan.Media.Abstractions;

/// <summary>
/// 可选能力：内部自带播放时钟的解封装器（如 VLC 一体化解封装+解码）的暂停透传。
/// </summary>
/// <remarks>
/// <para>拉式解封装器（FFmpeg/MF 等）无需此能力：暂停由缓冲层停止读取天然实现，内部无自走时钟。
/// 回调推帧且内部时钟自走的后端必须透传暂停，否则暂停期内部继续解码丢帧、恢复时时间线跳前。</para>
/// <para>播放器在 Pause/Play 路径经 pattern matching 探测并调用；实现须幂等（重复同态调用无副作用）。</para>
/// </remarks>
public interface IPausableDemuxer
{
    /// <summary>
    /// 设置内部播放时钟的暂停态。
    /// </summary>
    /// <param name="paused">true 暂停内部时钟与帧交付；false 恢复。</param>
    void SetPaused(bool paused);
}
