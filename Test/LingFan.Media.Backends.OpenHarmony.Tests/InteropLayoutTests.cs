using System.Runtime.InteropServices;
using LingFan.Media.Backends.OpenHarmony.Interop;

namespace LingFan.Media.Backends.OpenHarmony.Tests;

// 原生结构布局判据：期望值来自 NDK 头文件的字段声明（外部权威）。
// 红的时候说明结构布局与原生 ABI 不符——这类错误在真机上表现为字段串位/内存损坏。
public class InteropLayoutTests
{
    [Fact]
    public void AvBufferAttr_MatchesNativeAbi()
    {
        // native_avbuffer_info.h: int64 pts; int32 size; int32 offset; uint32 flags。
        // C sizeof 含尾部对齐填充 = 24（8 字节对齐）；字段偏移 0/8/12/16。
        Marshal.SizeOf<OhosAvBufferAttr>().Should().Be(24);
        Marshal.OffsetOf<OhosAvBufferAttr>(nameof(OhosAvBufferAttr.Pts)).Should().Be((nint)0);
        Marshal.OffsetOf<OhosAvBufferAttr>(nameof(OhosAvBufferAttr.Size)).Should().Be((nint)8);
        Marshal.OffsetOf<OhosAvBufferAttr>(nameof(OhosAvBufferAttr.Offset)).Should().Be((nint)12);
        Marshal.OffsetOf<OhosAvBufferAttr>(nameof(OhosAvBufferAttr.Flags)).Should().Be((nint)16);
    }

    [Fact]
    public void AvDataSource_MatchesNativeAbi()
    {
        // native_avcodec_base.h: int64 size; 函数指针 readAt => 16 字节（64 位）。
        Marshal.SizeOf<OhosAvDataSource>().Should().Be(16);
        Marshal.OffsetOf<OhosAvDataSource>(nameof(OhosAvDataSource.Size)).Should().Be((nint)0);
        Marshal.OffsetOf<OhosAvDataSource>(nameof(OhosAvDataSource.ReadAt)).Should().Be((nint)8);
        Marshal.SizeOf<OhosAvDataSourceExt>().Should().Be(16);
    }

    [Fact]
    public void BufferFlags_MatchNativeValues()
    {
        // native_avbuffer_info.h 的位定义（外部权威）。
        ((uint)OhosAvBufferFlags.Eos).Should().Be(1u);
        ((uint)OhosAvBufferFlags.SyncFrame).Should().Be(2u);
        ((uint)OhosAvBufferFlags.IncompleteFrame).Should().Be(4u);
        ((uint)OhosAvBufferFlags.CodecData).Should().Be(8u);
    }

    [Fact]
    public void ErrCode_MatchNativeValues()
    {
        // native_averrors.h 的枚举值（外部权威）。
        ((int)OhosAvErrCode.Ok).Should().Be(0);
        ((int)OhosAvErrCode.NoMemory).Should().Be(1);
        ((int)OhosAvErrCode.InvalidVal).Should().Be(3);
        ((int)OhosAvErrCode.TryAgainLater).Should().Be(5410006);
    }

    [Fact]
    public void PixelFormat_MatchNativeValues()
    {
        // native_avformat.h 的枚举值（外部权威）。
        ((int)OhosAvPixelFormat.YuvI420).Should().Be(1);
        ((int)OhosAvPixelFormat.Nv12).Should().Be(2);
        ((int)OhosAvPixelFormat.Nv21).Should().Be(3);
        ((int)OhosAvPixelFormat.SurfaceFormat).Should().Be(4);
        ((int)OhosAvPixelFormat.Rgba).Should().Be(5);
    }

    [Fact]
    public void SeekMode_MatchNativeValues()
    {
        // native_avcodec_base.h 的枚举值（外部权威）。
        ((int)OhosAvSeekMode.NextSync).Should().Be(0);
        ((int)OhosAvSeekMode.PreviousSync).Should().Be(1);
        ((int)OhosAvSeekMode.ClosestSync).Should().Be(2);
    }
}