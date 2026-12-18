namespace LingFan.Media.Outputs.OHAudio;

/// <summary>
/// 声道数到 OHAudio 标准声道布局位掩码（<c>OH_AudioChannelLayout</c>）的映射。
/// </summary>
/// <remarks>
/// <para>位定义取自 NDK <c>multimedia/native_audio_channel_layout.h</c>：FRONT_LEFT=1&lt;&lt;0、
/// FRONT_RIGHT=1&lt;&lt;1、FRONT_CENTER=1&lt;&lt;2、LOW_FREQUENCY=1&lt;&lt;3、BACK_LEFT=1&lt;&lt;4、
/// BACK_RIGHT=1&lt;&lt;5、SIDE_LEFT=1&lt;&lt;9、SIDE_RIGHT=1&lt;&lt;10。</para>
/// <para>未知声道数返回 0（未定义布局），调用方只设置声道数、不调用 SetChannelLayout。</para>
/// </remarks>
internal static class OHAudioChannelLayout
{
    /// <summary>声道数转布局位掩码；未知声道数返回 0。</summary>
    /// <param name="channels">声道数。</param>
    /// <returns>布局位掩码；0 表示未知（不设置布局）。</returns>
    public static ulong For(int channels) => channels switch
    {
        1 => 1UL << 2,                                  // MONO = FRONT_CENTER
        2 => (1UL << 0) | (1UL << 1),                   // STEREO = FRONT_LEFT | FRONT_RIGHT
        3 => (1UL << 0) | (1UL << 1) | (1UL << 3),      // 2.1 = STEREO | LFE
        4 => (1UL << 0) | (1UL << 1) | (1UL << 4) | (1UL << 5), // QUAD = FRONT_LEFT/RIGHT | BACK_LEFT/RIGHT
        6 => (1UL << 0) | (1UL << 1) | (1UL << 2) | (1UL << 3) | (1UL << 4) | (1UL << 5), // 5.1
        8 => (1UL << 0) | (1UL << 1) | (1UL << 2) | (1UL << 3) | (1UL << 4) | (1UL << 5) | (1UL << 9) | (1UL << 10), // 7.1
        _ => 0UL,
    };
}
