using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Backends.MediaFoundation.Demuxer;

/// <summary>
/// 把 <see cref="IMediaStream"/> 适配为 <c>IMFByteStream</c> COM 对象，供
/// <c>MFCreateSourceReaderFromByteStream</c> 消费。
/// </summary>
/// <remarks>
/// <para>网络源经本对象读取：连接由本库按已校验目标建立，MF 不再自行解析地址与建连。</para>
/// <para><b>vtable 顺序以 SDK 头文件为准</b>（<c>mfobjects.h</c> 的 <c>IMFByteStreamVtbl</c>）：
/// IUnknown 占 0-2，其后依次为 GetCapabilities(3)、GetLength(4)、SetLength(5)、
/// GetCurrentPosition(6)、SetCurrentPosition(7)、IsEndOfStream(8)、Read(9)、BeginRead(10)、
/// EndRead(11)、Write(12)、BeginWrite(13)、EndWrite(14)、Seek(15)、Flush(16)、Close(17)。</para>
/// <para><b>异常</b>：全部入口为 <c>UnmanagedCallersOnly</c>，任何托管异常都不得逃逸，统一转 HRESULT。</para>
/// <para><b>线程</b>：MF 在其自有线程调用本对象，内部以锁串行化对流的访问。</para>
/// <para><b>生命周期</b>：对象归创建它的解封装器所有，须在释放 SourceReader 之后再 <see cref="Dispose"/>。</para>
/// </remarks>
[SupportedOSPlatform("windows")]
internal sealed unsafe class MfManagedByteStream : IDisposable
{
    private const int S_OK = 0;
    private const int E_NOTIMPL = unchecked((int)0x80004001);
    private const int E_NOINTERFACE = unchecked((int)0x80004002);
    private const int E_FAIL = unchecked((int)0x80004005);
    private const int E_INVALIDARG = unchecked((int)0x80070057);

    private const uint MFBYTESTREAM_IS_READABLE = 0x00000001;
    private const uint MFBYTESTREAM_IS_SEEKABLE = 0x00000004;

    private const int SeekOriginBegin = 0;   // msoBegin
    private const int SeekOriginCurrent = 1; // msoCurrent

    private static readonly Guid IID_IUnknown = new("00000000-0000-0000-c000-000000000046");
    private static readonly Guid IID_IMFByteStream = new("ad4c1b00-4bf7-422f-9175-756693d9130d");

    private static readonly IntPtr* Vtbl = CreateVtbl();

    private readonly IMediaStream _stream;
    private readonly object _gate = new();
    private GCHandle _handle;
    private IntPtr _self;
    private int _refCount = 1;
    private bool _released;
    private bool _disposed;

    /// <summary>以已建连的媒体流构造字节流对象。</summary>
    /// <param name="stream">媒体数据流（网络源须已建连）。</param>
    public MfManagedByteStream(IMediaStream stream)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        _handle = GCHandle.Alloc(this);
        _self = Marshal.AllocHGlobal(2 * sizeof(IntPtr));
        ((IntPtr*)_self)[0] = (IntPtr)Vtbl;
        ((IntPtr*)_self)[1] = GCHandle.ToIntPtr(_handle);
    }

    /// <summary>COM 对象地址（首个字段为 vtable 指针）。</summary>
    public IntPtr ComObject => _self;

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // 先放句柄再放对象内存：迟到调用在句柄失效后得到可捕获的异常而非访问已释放内存。
        if (_handle.IsAllocated) _handle.Free();
        if (_self != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_self);
            _self = IntPtr.Zero;
        }
    }

    private static IntPtr* CreateVtbl()
    {
        var vtbl = (IntPtr*)Marshal.AllocHGlobal(18 * sizeof(IntPtr));
        vtbl[0] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&QueryInterface;
        vtbl[1] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&AddRef;
        vtbl[2] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&Release;
        vtbl[3] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)&GetCapabilities;
        vtbl[4] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, ulong*, int>)&GetLength;
        vtbl[5] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, ulong, int>)&SetLength;
        vtbl[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, ulong*, int>)&GetCurrentPosition;
        vtbl[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, ulong, int>)&SetCurrentPosition;
        vtbl[8] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int*, int>)&IsEndOfStream;
        vtbl[9] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, byte*, uint, uint*, int>)&Read;
        vtbl[10] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, byte*, uint, IntPtr, IntPtr, int>)&BeginRead;
        vtbl[11] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint*, int>)&EndRead;
        vtbl[12] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, byte*, uint, uint*, int>)&Write;
        vtbl[13] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, byte*, uint, IntPtr, IntPtr, int>)&BeginWrite;
        vtbl[14] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint*, int>)&EndWrite;
        vtbl[15] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int, long, uint, ulong*, int>)&Seek;
        vtbl[16] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int>)&Flush;
        vtbl[17] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int>)&Close;
        return vtbl;
    }

    private static MfManagedByteStream Self(IntPtr self)
        => (MfManagedByteStream)GCHandle.FromIntPtr(((IntPtr*)self)[1]).Target!;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int QueryInterface(IntPtr self, Guid* riid, IntPtr* ppv)
    {
        try
        {
            if (ppv == null || riid == null) return E_INVALIDARG;
            Guid iid = *riid;
            if (iid == IID_IUnknown || iid == IID_IMFByteStream)
            {
                *ppv = self;
                Interlocked.Increment(ref Self(self)._refCount);
                return S_OK;
            }
            *ppv = IntPtr.Zero;
            return E_NOINTERFACE;
        }
        catch { return E_FAIL; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint AddRef(IntPtr self)
    {
        try { return (uint)Interlocked.Increment(ref Self(self)._refCount); }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint Release(IntPtr self)
    {
        try
        {
            var s = Self(self);
            int count = Interlocked.Decrement(ref s._refCount);
            if (count <= 0) s._released = true; // 内存归解封装器所有，此处不释放，避免迟到调用访问已释放内存
            return (uint)Math.Max(count, 0);
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetCapabilities(IntPtr self, uint* pdwCapabilities)
    {
        try
        {
            var s = Self(self);
            uint caps = MFBYTESTREAM_IS_READABLE;
            if (s._stream.CanSeek) caps |= MFBYTESTREAM_IS_SEEKABLE;
            if (pdwCapabilities != null) *pdwCapabilities = caps;
            return S_OK;
        }
        catch { return E_FAIL; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetLength(IntPtr self, ulong* pqwLength)
    {
        try
        {
            var s = Self(self);
            long len;
            lock (s._gate) len = s._stream.Length;
            if (len < 0 || pqwLength == null) return E_FAIL; // 长度未知时如实失败，不谎报 0
            *pqwLength = (ulong)len;
            return S_OK;
        }
        catch { return E_FAIL; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int SetLength(IntPtr self, ulong qwLength) => E_NOTIMPL;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetCurrentPosition(IntPtr self, ulong* pqwPosition)
    {
        try
        {
            var s = Self(self);
            long pos;
            lock (s._gate) pos = s._stream.Position;
            if (pos < 0 || pqwPosition == null) return E_FAIL;
            *pqwPosition = (ulong)pos;
            return S_OK;
        }
        catch { return E_FAIL; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int SetCurrentPosition(IntPtr self, ulong qwPosition)
    {
        try
        {
            var s = Self(self);
            if (!s._stream.CanSeek) return E_FAIL;
            lock (s._gate) s._stream.Seek((long)qwPosition, System.IO.SeekOrigin.Begin);
            return S_OK;
        }
        catch { return E_FAIL; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int IsEndOfStream(IntPtr self, int* pfEndOfStream)
    {
        try
        {
            var s = Self(self);
            long len, pos;
            lock (s._gate) { len = s._stream.Length; pos = s._stream.Position; }
            if (pfEndOfStream != null) *pfEndOfStream = len >= 0 && pos >= len ? 1 : 0;
            return S_OK;
        }
        catch { return E_FAIL; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Read(IntPtr self, byte* pb, uint cb, uint* pcbRead)
    {
        try
        {
            var s = Self(self);
            if (s._released || s._disposed) return E_FAIL;
            if (pcbRead != null) *pcbRead = 0;
            if (pb == null || cb == 0) return S_OK;
            int size = cb > int.MaxValue ? int.MaxValue : (int)cb;
            int read;
            lock (s._gate) read = s._stream.Read(new Span<byte>(pb, size));
            if (read < 0) read = 0;
            if (pcbRead != null) *pcbRead = (uint)read;
            return S_OK;
        }
        catch { return E_FAIL; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int BeginRead(IntPtr self, byte* pb, uint cb, IntPtr pCallback, IntPtr punkState) => E_NOTIMPL;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int EndRead(IntPtr self, IntPtr pResult, uint* pcbRead) => E_NOTIMPL;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Write(IntPtr self, byte* pb, uint cb, uint* pcbWritten) => E_NOTIMPL;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int BeginWrite(IntPtr self, byte* pb, uint cb, IntPtr pCallback, IntPtr punkState) => E_NOTIMPL;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int EndWrite(IntPtr self, IntPtr pResult, uint* pcbWritten) => E_NOTIMPL;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Seek(IntPtr self, int seekOrigin, long offset, uint flags, ulong* pqwCurrentPosition)
    {
        try
        {
            var s = Self(self);
            if (!s._stream.CanSeek) return E_FAIL;
            System.IO.SeekOrigin origin = seekOrigin switch
            {
                SeekOriginBegin => System.IO.SeekOrigin.Begin,
                SeekOriginCurrent => System.IO.SeekOrigin.Current,
                _ => (System.IO.SeekOrigin)(-1),
            };
            if ((int)origin < 0) return E_INVALIDARG;
            long pos;
            lock (s._gate) pos = s._stream.Seek(offset, origin);
            if (pqwCurrentPosition != null) *pqwCurrentPosition = (ulong)(pos < 0 ? 0 : pos);
            return S_OK;
        }
        catch { return E_FAIL; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Flush(IntPtr self) => S_OK;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Close(IntPtr self) => S_OK; // 底层流归解封装器所有，此处不关
}
