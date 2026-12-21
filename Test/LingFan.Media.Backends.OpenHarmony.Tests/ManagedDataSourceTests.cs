using LingFan.Media.Backends.OpenHarmony.Demuxer;
using LingFan.Media.TestSupport;

namespace LingFan.Media.Backends.OpenHarmony.Tests;

// 数据源桥读取语义判据：readAt 的绝对定位读取/EOF/错误契约（NDK OH_AVDataSource 语义）。
// 用真实内存流驱动读写位置，不 mock 返回值。红的时候说明桥的读取语义被改坏
// （错位读、EOF 假成功、异常穿透）。ReadAtCore 是纯地址语义，不触原生库，桌面可测。
public unsafe class ManagedDataSourceTests
{
    private static byte[] Pattern(int n)
    {
        var data = new byte[n];
        for (int i = 0; i < n; i++) data[i] = (byte)(i % 251);
        return data;
    }

    [Fact]
    public void ReadAt_AbsolutePosition_ReturnsExactBytes()
    {
        var data = Pattern(1024);
        var stream = new MemoryMediaStream(data);
        using var bridge = new OpenHarmonyManagedDataSource(stream);

        byte* buf = (byte*)NativeMemory.Alloc(256);
        try
        {
            // 从偏移 100 读 256 字节：内容必须与源逐字节一致（绝对定位，不是顺序读）。
            int n = bridge.ReadAtCore((nint)buf, 256, 256, pos: 100);
            n.Should().Be(256);
            new ReadOnlySpan<byte>(buf, 256).ToArray().Should().Equal(data.AsSpan(100, 256).ToArray());

            // 乱序再读另一段：桥必须自行 Seek，不依赖上次位置。
            n = bridge.ReadAtCore((nint)buf, 256, 64, pos: 0);
            n.Should().Be(64);
            new ReadOnlySpan<byte>(buf, 64).ToArray().Should().Equal(data.AsSpan(0, 64).ToArray());
        }
        finally
        {
            NativeMemory.Free(buf);
        }
    }

    [Fact]
    public void ReadAt_NearEof_ReturnsPartialThenMinusOne()
    {
        var data = Pattern(100);
        var stream = new MemoryMediaStream(data);
        using var bridge = new OpenHarmonyManagedDataSource(stream);

        byte* buf = (byte*)NativeMemory.Alloc(256);
        try
        {
            // 越过流尾的请求：返回实际可读的 10 字节（短读）。
            int n = bridge.ReadAtCore((nint)buf, 256, 256, pos: 90);
            n.Should().Be(10);

            // 已在流尾：请求非零却读不到任何字节，契约返回 -1（不是 0 假成功）。
            bridge.ReadAtCore((nint)buf, 256, 256, pos: 100).Should().Be(-1);
        }
        finally
        {
            NativeMemory.Free(buf);
        }
    }

    [Fact]
    public void ReadAt_LengthClampedToCapacity()
    {
        var data = Pattern(1024);
        var stream = new MemoryMediaStream(data);
        using var bridge = new OpenHarmonyManagedDataSource(stream);

        byte* buf = (byte*)NativeMemory.Alloc(64);
        try
        {
            // 请求 256 但容量只有 64：只能写 64，绝不越界。
            int n = bridge.ReadAtCore((nint)buf, 64, 256, pos: 0);
            n.Should().Be(64);
        }
        finally
        {
            NativeMemory.Free(buf);
        }
    }

    [Fact]
    public void ReadAt_InvalidArguments_ReturnMinusOne()
    {
        var stream = new MemoryMediaStream(Pattern(16));
        using var bridge = new OpenHarmonyManagedDataSource(stream);

        byte* buf = (byte*)NativeMemory.Alloc(16);
        try
        {
            bridge.ReadAtCore(nint.Zero, 16, 16, 0).Should().Be(-1); // 空地址
            bridge.ReadAtCore((nint)buf, 16, 0, 0).Should().Be(-1);  // 零长度
            bridge.ReadAtCore((nint)buf, 0, 16, 0).Should().Be(-1);  // 零容量
        }
        finally
        {
            NativeMemory.Free(buf);
        }
    }

    [Fact]
    public void ReadAt_AfterDispose_ReturnMinusOne()
    {
        var stream = new MemoryMediaStream(Pattern(16));
        var bridge = new OpenHarmonyManagedDataSource(stream);
        byte* buf = (byte*)NativeMemory.Alloc(16);
        try
        {
            bridge.Dispose();
            bridge.ReadAtCore((nint)buf, 16, 16, 0).Should().Be(-1);
            bridge.Dispose(); // 幂等：重复释放不抛
        }
        finally
        {
            NativeMemory.Free(buf);
        }
    }

    [Fact]
    public void ReadAt_StreamSeekThrows_ReturnMinusOneNotCrash()
    {
        // 不可定位流：Seek 抛 NotSupportedException，桥必须转 -1（异常绝不穿透原生边界）。
        var stream = new MemoryMediaStream(Pattern(16), canSeek: false);
        using var bridge = new OpenHarmonyManagedDataSource(stream);

        byte* buf = (byte*)NativeMemory.Alloc(16);
        try
        {
            bridge.ReadAtCore((nint)buf, 16, 16, pos: 8).Should().Be(-1);
        }
        finally
        {
            NativeMemory.Free(buf);
        }
    }

    [Fact]
    public void StructPtr_PinnedLayout_SizeMatchesStream()
    {
        var stream = new MemoryMediaStream(Pattern(4096));
        using var bridge = new OpenHarmonyManagedDataSource(stream);

        bridge.StructPtr.Should().NotBe(nint.Zero);
        bridge.UserData.Should().NotBe(nint.Zero);
        // 原生结构首字段是 size，必须等于流长度。
        Marshal.ReadInt64(bridge.StructPtr).Should().Be(4096);
        // readAt 函数指针非空。
        Marshal.ReadIntPtr(bridge.StructPtr, 8).Should().NotBe(nint.Zero);
    }
}