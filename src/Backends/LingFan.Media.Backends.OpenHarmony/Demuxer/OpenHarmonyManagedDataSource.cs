using LingFan.Media.Backends.OpenHarmony.Interop;

namespace LingFan.Media.Backends.OpenHarmony.Demuxer;

/// <summary>
/// 桥接 <see cref="IMediaStream"/> 到 OH_AVDataSourceExt：原生解封装器经 readAt 回调读取受管流
/// （文件/网络/内存流统一走此路径，网络源复用 Sources 的 SSRF 策略，不把地址交给原生网络栈）。
/// </summary>
/// <remarks>
/// <para><b>生命周期</b>：结构体原生内存与委托 thunk 由本类钉扎，须活到 OH_AVSource 销毁之后；
/// <see cref="Dispose"/> 在 source/demuxer 销毁后调用。不释放底层流——流归 demuxer 所有。</para>
/// <para><b>线程安全</b>：原生可能多线程调 readAt，锁串行化对流的 Seek+Read。</para>
/// <para><b>回调边界</b>：readAt 是 C 函数指针签名（同步边界），只能同步调用
/// <see cref="IMediaStream.Read"/>；建连已在 OpenAsync 异步路径完成。
/// 任何托管异常不得穿透原生边界，统一转 -1。</para>
/// </remarks>
internal sealed unsafe class OpenHarmonyManagedDataSource : IDisposable
{
    private readonly IMediaStream _stream;
    private readonly object _gate = new();
    private GCHandle _selfHandle;
    private nint _structPtr;
    private bool _disposed;

    /// <summary>用指定媒体流构造数据源桥（分配原生结构并钉扎回调）。</summary>
    /// <param name="stream">媒体数据流（须已建连）。</param>
    public OpenHarmonyManagedDataSource(IMediaStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        _stream = stream;

        _selfHandle = GCHandle.Alloc(this);
        var native = new OhosAvDataSourceExt
        {
            Size = stream.Length,
            ReadAt = (nint)(delegate* unmanaged[Cdecl]<nint, int, long, nint, int>)&ReadAtCallback,
        };
        _structPtr = (nint)NativeMemory.AllocZeroed((nuint)sizeof(OhosAvDataSourceExt));
        *(OhosAvDataSourceExt*)_structPtr = native;
    }

    /// <summary>原生结构指针（传给 OH_AVSource_CreateWithDataSourceExt）。</summary>
    public nint StructPtr => _structPtr;

    /// <summary>userData（GCHandle 指针，回调内还原实例）。</summary>
    public nint UserData => GCHandle.ToIntPtr(_selfHandle);

    /// <summary>readAt 原生回调：从绝对偏移 pos 读最多 length 字节到 OH_AVBuffer。</summary>
    /// <remarks>UnmanagedCallersOnly 回调内任何托管异常穿透原生边界即进程中止——全体 try/catch 兜底。</remarks>
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    private static int ReadAtCallback(nint buffer, int length, long pos, nint userData)
    {
        try
        {
            var self = GCHandle.FromIntPtr(userData).Target as OpenHarmonyManagedDataSource;
            if (self is null || buffer == nint.Zero) return -1;
            nint addr = OhosMediaCore.OH_AVBuffer_GetAddr(buffer);
            int capacity = OhosMediaCore.OH_AVBuffer_GetCapacity(buffer);
            return self.ReadAtCore(addr, capacity, length, pos);
        }
        catch (Exception)
        {
            // 此处必须吞掉异常，否则托管异常穿透原生回调边界导致进程中止。
            return -1;
        }
    }

    /// <summary>读取核心（纯地址语义，不触原生库）：从流绝对偏移 pos 读最多 min(length, capacity) 字节到 addr。</summary>
    /// <param name="addr">目标地址。</param>
    /// <param name="capacity">目标缓冲容量。</param>
    /// <param name="length">请求字节数。</param>
    /// <param name="pos">流内绝对偏移。</param>
    /// <returns>实际读取字节数；错误/EOF 返回 -1。</returns>
    internal int ReadAtCore(nint addr, int capacity, int length, long pos)
    {
        if (_disposed || addr == nint.Zero || length <= 0) return -1;
        int want = Math.Min(length, capacity);
        if (want <= 0) return -1;

        try
        {
            lock (_gate)
            {
                if (_stream.Position != pos)
                    _stream.Seek(pos, SeekOrigin.Begin);

                var dst = new Span<byte>((void*)addr, want);
                int total = 0;
                while (total < want)
                {
                    int r = _stream.Read(dst.Slice(total));
                    if (r == 0) break; // 底层 EOF
                    total += r;
                }
                // want>0 却读不到任何字节 = 已到流末尾，按错误/EOF 契约返回 -1。
                return total > 0 ? total : -1;
            }
        }
        catch (Exception)
        {
            // 任何 I/O 异常转为 -1，绝不穿透到原生读取栈。
            return -1;
        }
    }

    /// <summary>释放原生结构与钉扎句柄（须在 OH_AVSource 销毁后调用）。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_structPtr != nint.Zero)
        {
            NativeMemory.Free((void*)_structPtr);
            _structPtr = nint.Zero;
        }
        if (_selfHandle.IsAllocated) _selfHandle.Free();
    }
}