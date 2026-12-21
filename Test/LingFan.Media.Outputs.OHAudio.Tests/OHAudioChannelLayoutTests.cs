using LingFan.Media.Outputs.OHAudio;

namespace LingFan.Media.Outputs.OHAudio.Tests;

// 声道布局位掩码判据：期望值取自 NDK multimedia/native_audio_channel_layout.h 的枚举定义，
// 不复述实现公式。红的时候说明声道数与布局不对应，设备会按错误声道位置混音或拒绝建流。
public class OHAudioChannelLayoutTests
{
    [Theory]
    [InlineData(1, 1UL << 2)]                                                    // CH_LAYOUT_MONO = FRONT_CENTER
    [InlineData(2, (1UL << 0) | (1UL << 1))]                                     // CH_LAYOUT_STEREO = FRONT_LEFT | FRONT_RIGHT
    [InlineData(3, (1UL << 0) | (1UL << 1) | (1UL << 3))]                        // CH_LAYOUT_2POINT1 = STEREO | LFE
    [InlineData(4, (1UL << 0) | (1UL << 1) | (1UL << 4) | (1UL << 5))]           // CH_LAYOUT_QUAD = STEREO | BACK_LEFT | BACK_RIGHT
    [InlineData(6, 0x3FUL)]                                                      // CH_LAYOUT_5POINT1_BACK = 位 0..5
    [InlineData(8, 0x3FUL | (1UL << 9) | (1UL << 10))]                           // CH_LAYOUT_7POINT1 = 5.1 | SIDE_LEFT | SIDE_RIGHT
    public void For_KnownChannels_ReturnsNdkLayoutMask(int channels, ulong expected)
    {
        OHAudioChannelLayout.For(channels).Should().Be(expected);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(9)]
    [InlineData(16)]
    public void For_UnknownChannels_ReturnsZero(int channels)
    {
        OHAudioChannelLayout.For(channels).Should().Be(0UL);
    }
}
