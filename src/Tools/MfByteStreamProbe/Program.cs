using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LingFan.Media.Abstractions;
using LingFan.Media.Sources;
using Microsoft.Extensions.DependencyInjection;

namespace MfByteStreamProbe;

// MediaFoundation 字节流互操作最小复现探针。
//
// 只验证一件事：把一个媒体流适配为 IMFByteStream，交给 MFCreateSourceReaderFromByteStream，并读出若干采样。
// 不挂任何媒体管线，便于在原生调试器下定位崩溃栈。
//
// 用法：
//   MfByteStreamProbe [--file <路径> | --url <地址>] [--samples <N>] [--trace]
//
// 关键结论（已验证）：
//   异步读取必须用 MFCreateAsyncResult + MFInvokeCallback 派发——由 MF 创建异步结果并负责回调投递。
//   自行实现 IMFAsyncResult、或经 MFPutWorkItem 转发回调，MF 的回调均不会被调用或会崩溃。
//
// vtable 槽位与 IID 全部取自 Windows SDK 头文件：
//   mfobjects.h  IMFByteStreamVtbl / IMFAsyncResultVtbl
//   mfreadwrite.h IMFSourceReaderVtbl
//   本探针的 VTable.Get 按「绝对槽位」索引（与后端 MfVTable 的相对槽位约定不同）。

internal static partial class Program
{
    private const int S_OK = 0;
    private const int E_NOTIMPL = unchecked((int)0x80004001);
    private const int E_NOINTERFACE = unchecked((int)0x80004002);
    private const int E_FAIL = unchecked((int)0x80004005);
    private const int E_INVALIDARG = unchecked((int)0x80070057);

    private static bool _trace;

    private static void Trace(string message)
    {
        if (!_trace) return;
        Console.Out.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {message}");
        Console.Out.Flush();
    }

    private static async Task<int> Main(string[] args)
    {
        string file = "Resources/Video/m1.mp4";
        string? url = null;
        string? serveFile = null;
        int samples = 30;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--file" when i + 1 < args.Length: file = args[++i]; break;
                case "--url" when i + 1 < args.Length: url = args[++i]; break;
                case "--serve" when i + 1 < args.Length: serveFile = args[++i]; break;
                case "--samples" when i + 1 < args.Length: samples = int.Parse(args[++i]); break;
                case "--trace": _trace = true; break;
            }
        }

        using var server = serveFile is null ? null : new LocalRangeServer(serveFile);
        if (server is not null) url = server.Url;

        IMediaStream mediaStream;
        if (url is not null)
        {
            var services = new ServiceCollection();
            services.AddHttpClient();
            var provider = services.BuildServiceProvider();
            var factory = new MediaStreamFactory(provider.GetRequiredService<IHttpClientFactory>());
            var source = new NetworkMediaSource(url, allowPrivateAddresses: true);
            mediaStream = await factory.CreateAsync(source);
            await mediaStream.ConnectAsync();
            Console.WriteLine($"源=网络 {url} 长度={mediaStream.Length} 可定位={mediaStream.CanSeek}");
        }
        else
        {
            if (!File.Exists(file))
            {
                Console.Error.WriteLine($"找不到文件：{file}");
                return 2;
            }
            mediaStream = new FileMediaStream(new FileMediaSource(file));
            Console.WriteLine($"源=文件 长度={mediaStream.Length} 可定位={mediaStream.CanSeek}");
        }

        Console.WriteLine($"采样数={samples} 追踪={_trace}");

        int hr = Native.MFStartup(0x00020070, 0);
        if (hr < 0)
        {
            Console.Error.WriteLine($"MFStartup 失败 0x{hr:X8}");
            return 3;
        }

        try
        {
            var stream = new ProbeByteStream(mediaStream);
            IntPtr reader = IntPtr.Zero;
            try
            {
                hr = Native.MFCreateSourceReaderFromByteStream(stream.ComObject, IntPtr.Zero, out reader);
                Console.WriteLine($"MFCreateSourceReaderFromByteStream hr=0x{hr:X8}");
                if (hr < 0 || reader == IntPtr.Zero) return 4;

                // SetStreamSelection 绝对槽 4
                var setSelection = VTable.Get<Native.SetStreamSelection>(reader, 4);
                setSelection(reader, 0xFFFFFFFE, 1);

                // ReadSample 绝对槽 9
                var readSample = VTable.Get<Native.ReadSample>(reader, 9);
                int delivered = 0;
                for (int i = 0; i < samples; i++)
                {
                    int hrRead = readSample(reader, 0xFFFFFFFC, 0, out uint actualIndex, out uint flags, out long timestamp, out IntPtr sample);
                    if (sample != IntPtr.Zero) Marshal.Release(sample);
                    if (hrRead < 0)
                    {
                        Console.WriteLine($"第 {i} 次 ReadSample 失败 hr=0x{hrRead:X8}");
                        break;
                    }
                    if ((flags & 0x00000001) != 0) // MF_SOURCE_READERF_ENDOFSTREAM
                    {
                        Console.WriteLine($"第 {i} 次到达流末");
                        break;
                    }
                    delivered++;
                    if (i < 3 || i % 10 == 0)
                        Console.WriteLine($"  #{i} 流={actualIndex} 标志=0x{flags:X} 时间戳={timestamp}");
                }

                Console.WriteLine($"交付采样数={delivered}");
                return delivered > 0 ? 0 : 5;
            }
            finally
            {
                if (reader != IntPtr.Zero) Marshal.Release(reader);
                stream.Dispose();
                mediaStream.Close();
            }
        }
        finally
        {
            Native.MFShutdown();
        }
    }

    private static class VTable
    {
        public static T Get<T>(IntPtr obj, int absoluteSlot) where T : Delegate
        {
            IntPtr vtbl = Marshal.ReadIntPtr(obj);
            IntPtr fn = Marshal.ReadIntPtr(vtbl, absoluteSlot * IntPtr.Size);
            return Marshal.GetDelegateForFunctionPointer<T>(fn);
        }
    }

    private static partial class Native
    {
        private const string Mfplat = "mfplat.dll";
        private const string Mfreadwrite = "mfreadwrite.dll";

        [LibraryImport(Mfplat)]
        public static partial int MFStartup(uint version, uint flags);

        [LibraryImport(Mfplat)]
        public static partial int MFShutdown();

        [LibraryImport(Mfreadwrite)]
        public static partial int MFCreateSourceReaderFromByteStream(IntPtr pByteStream, IntPtr pAttributes, out IntPtr ppSourceReader);

        [LibraryImport(Mfplat)]
        public static partial int MFCreateAsyncResult(IntPtr pUnknownObject, IntPtr pCallback, IntPtr punkState, out IntPtr ppAsyncResult);

        [LibraryImport(Mfplat)]
        public static partial int MFInvokeCallback(IntPtr pAsyncResult);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        public delegate int SetStreamSelection(IntPtr self, uint streamIndex, int selected);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        public delegate int ReadSample(IntPtr self, uint streamIndex, uint controlFlags,
            out uint actualStreamIndex, out uint streamFlags, out long timestamp, out IntPtr sample);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        public delegate int AsyncResultSetStatus(IntPtr self, int hrStatus);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        public delegate int AsyncResultGetObject(IntPtr self, out IntPtr ppObject);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        public delegate int AsyncResultGetStatus(IntPtr self);
    }

    /// <summary>IMFByteStream 实现（对象内存只有 vtable 指针，实例经静态登记表反查）。</summary>
    private sealed unsafe class ProbeByteStream : IDisposable
    {
        private static readonly Guid IID_IUnknown = new("00000000-0000-0000-c000-000000000046");
        private static readonly Guid IID_IMFByteStream = new("ad4c1b00-4bf7-422f-9175-756693d9130d");

        private static readonly IntPtr* Vtbl = CreateVtbl();
        private static readonly ConcurrentDictionary<IntPtr, ProbeByteStream> Registry = new();

        private readonly IMediaStream _file;
        private readonly object _gate = new();
        private IntPtr _self;
        private int _refCount = 1;
        private bool _disposed;

        public ProbeByteStream(IMediaStream file)
        {
            _file = file;
            _self = Marshal.AllocHGlobal(IntPtr.Size);
            *(IntPtr*)_self = (IntPtr)Vtbl;
            Registry[_self] = this;
        }

        public IntPtr ComObject => _self;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Registry.TryRemove(_self, out _);
            // 对象内存刻意不释放：MF 可能在释放后仍调用入口。
        }

        private static IntPtr* CreateVtbl()
        {
            var vtbl = (IntPtr*)Marshal.AllocHGlobal(18 * IntPtr.Size);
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

        private static ProbeByteStream? Lookup(IntPtr self) => Registry.TryGetValue(self, out var v) ? v : null;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int QueryInterface(IntPtr self, Guid* riid, IntPtr* ppv)
        {
            try
            {
                Trace("QueryInterface");
                if (ppv == null || riid == null) return E_INVALIDARG;
                Guid iid = *riid;
                if (iid == IID_IUnknown || iid == IID_IMFByteStream)
                {
                    *ppv = self;
                    var s = Lookup(self);
                    if (s is not null) Interlocked.Increment(ref s._refCount);
                    return S_OK;
                }
                *ppv = IntPtr.Zero;
                return E_NOINTERFACE;
            }
            catch (Exception ex) { Trace($"QueryInterface 异常 {ex.GetType().Name}"); return E_FAIL; }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static uint AddRef(IntPtr self)
        {
            var s = Lookup(self);
            return s is null ? 1u : (uint)Interlocked.Increment(ref s._refCount);
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static uint Release(IntPtr self)
        {
            var s = Lookup(self);
            if (s is null) return 1;
            return (uint)Math.Max(Interlocked.Decrement(ref s._refCount), 0);
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int GetCapabilities(IntPtr self, uint* pdwCapabilities)
        {
            try
            {
                Trace("GetCapabilities");
                if (pdwCapabilities != null) *pdwCapabilities = 0x1 | 0x4; // READABLE | SEEKABLE
                return S_OK;
            }
            catch { return E_FAIL; }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int GetLength(IntPtr self, ulong* pqwLength)
        {
            try
            {
                var s = Lookup(self);
                if (s is null || pqwLength == null) return E_FAIL;
                *pqwLength = (ulong)s._file.Length;
                Trace($"GetLength -> {s._file.Length}");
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
                var s = Lookup(self);
                if (s is null || pqwPosition == null) return E_FAIL;
                lock (s._gate) *pqwPosition = (ulong)s._file.Position;
                return S_OK;
            }
            catch { return E_FAIL; }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int SetCurrentPosition(IntPtr self, ulong qwPosition)
        {
            try
            {
                var s = Lookup(self);
                if (s is null) return E_FAIL;
                lock (s._gate) s._file.Seek((long)qwPosition, SeekOrigin.Begin);
                Trace($"SetCurrentPosition -> {qwPosition}");
                return S_OK;
            }
            catch { return E_FAIL; }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int IsEndOfStream(IntPtr self, int* pfEndOfStream)
        {
            try
            {
                var s = Lookup(self);
                if (s is null || pfEndOfStream == null) return E_FAIL;
                lock (s._gate) *pfEndOfStream = s._file.Position >= s._file.Length ? 1 : 0;
                return S_OK;
            }
            catch { return E_FAIL; }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int Read(IntPtr self, byte* pb, uint cb, uint* pcbRead)
        {
            try
            {
                var s = Lookup(self);
                if (s is null) return E_FAIL;
                if (pcbRead != null) *pcbRead = 0;
                if (pb == null || cb == 0) return S_OK;
                int size = cb > int.MaxValue ? int.MaxValue : (int)cb;
                int read;
                lock (s._gate) read = s._file.Read(new Span<byte>(pb, size));
                if (pcbRead != null) *pcbRead = (uint)read;
                Trace($"Read cb={cb} -> {read}");
                return S_OK;
            }
            catch (Exception ex) { Trace($"Read 异常 {ex.GetType().Name}"); return E_FAIL; }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int BeginRead(IntPtr self, byte* pb, uint cb, IntPtr pCallback, IntPtr punkState)
        {
            try
            {
                var s = Lookup(self);
                if (s is null) return E_FAIL;
                if (pb == null || cb == 0 || pCallback == IntPtr.Zero) return E_INVALIDARG;
                Trace($"BeginRead cb={cb} 线程={Environment.CurrentManagedThreadId}");

                Marshal.AddRef(pCallback);
                if (punkState != IntPtr.Zero) Marshal.AddRef(punkState);

                IntPtr destination = (IntPtr)pb;
                int size = cb > int.MaxValue ? int.MaxValue : (int)cb;
                IntPtr callback = pCallback;

                ThreadPool.UnsafeQueueUserWorkItem(
                    state => ((ProbeByteStream)state!).CompleteRead(destination, size, callback, punkState), s);
                return S_OK;
            }
            catch (Exception ex) { Trace($"BeginRead 异常 {ex.GetType().Name}"); return E_FAIL; }
        }

        private void CompleteRead(IntPtr destination, int size, IntPtr callback, IntPtr state)
        {
            int status = S_OK;
            int read = 0;
            try
            {
                lock (_gate) read = _file.Read(new Span<byte>((void*)destination, size));
                if (read < 0) read = 0;
            }
            catch (Exception ex)
            {
                Trace($"CompleteRead 读异常 {ex.GetType().Name}");
                status = E_FAIL;
            }

            var readObject = new ProbeReadObject((uint)read);
            IntPtr asyncResult = IntPtr.Zero;
            try
            {
                int hr = Native.MFCreateAsyncResult(readObject.ComObject, callback, state, out asyncResult);
                Trace($"MFCreateAsyncResult hr=0x{hr:X8}");
                if (hr < 0 || asyncResult == IntPtr.Zero) return;

                // SetStatus 绝对槽 5
                var setStatus = VTable.Get<Native.AsyncResultSetStatus>(asyncResult, 5);
                setStatus(asyncResult, status);

                int hrInvoke = Native.MFInvokeCallback(asyncResult);
                Trace($"MFInvokeCallback hr=0x{hrInvoke:X8}");
            }
            catch (Exception ex)
            {
                Trace($"Dispatch 异常 {ex.GetType().Name}");
            }
            finally
            {
                if (asyncResult != IntPtr.Zero) Marshal.Release(asyncResult);
                Marshal.Release(callback);
                if (state != IntPtr.Zero) Marshal.Release(state);
                readObject.Release();
            }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int EndRead(IntPtr self, IntPtr pResult, uint* pcbRead)
        {
            try
            {
                Trace($"EndRead result=0x{pResult:X} 线程={Environment.CurrentManagedThreadId}");
                if (pResult == IntPtr.Zero) return E_INVALIDARG;

                // GetObject 绝对槽 6；GetStatus 绝对槽 4
                var getObject = VTable.Get<Native.AsyncResultGetObject>(pResult, 6);
                uint bytes = 0;
                if (getObject(pResult, out IntPtr obj) >= 0 && obj != IntPtr.Zero)
                {
                    bytes = ProbeReadObject.Lookup(obj)?.BytesRead ?? 0;
                    Marshal.Release(obj);
                }
                var getStatus = VTable.Get<Native.AsyncResultGetStatus>(pResult, 4);
                int status = getStatus(pResult);
                if (pcbRead != null) *pcbRead = bytes;
                Trace($"EndRead -> 字节={bytes} 状态=0x{status:X8}");
                return status;
            }
            catch (Exception ex) { Trace($"EndRead 异常 {ex.GetType().Name}"); return E_FAIL; }
        }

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
                var s = Lookup(self);
                if (s is null) return E_FAIL;
                SeekOrigin origin = seekOrigin switch
                {
                    0 => SeekOrigin.Begin,
                    1 => SeekOrigin.Current,
                    _ => (SeekOrigin)(-1),
                };
                if ((int)origin < 0) return E_INVALIDARG;
                long pos;
                lock (s._gate) pos = s._file.Seek(offset, origin);
                if (pqwCurrentPosition != null) *pqwCurrentPosition = (ulong)(pos < 0 ? 0 : pos);
                Trace($"Seek origin={seekOrigin} offset={offset} -> {pos}");
                return S_OK;
            }
            catch (Exception ex) { Trace($"Seek 异常 {ex.GetType().Name}: {ex.Message}"); return E_FAIL; }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int Flush(IntPtr self) => S_OK;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int Close(IntPtr self) => S_OK;
    }

    /// <summary>本地 Range 服务器：让网络流路径完全确定（无 CDN、无签名过期、无限流）。</summary>
    /// <remarks>用 TcpListener 手写最小 HTTP/1.1 响应：无需管理员权限，端口自动分配。</remarks>
    private sealed class LocalRangeServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly byte[] _content;
        private readonly CancellationTokenSource _cts = new();

        public LocalRangeServer(string path)
        {
            _content = File.ReadAllBytes(path);
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Url = $"http://127.0.0.1:{port}/{Path.GetFileName(path)}";
            _ = Task.Run(ServeAsync);
        }

        public string Url { get; }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            _cts.Dispose();
        }

        private async Task ServeAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch { return; }

                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            const char CR = (char)13;
            const char LF = (char)10;
            string crlf = new string(new[] { CR, LF });

            try
            {
                using (client)
                await using (var stream = client.GetStream())
                {
                    var header = new List<byte>();
                    byte[] one = new byte[1];
                    while (await stream.ReadAsync(one.AsMemory(0, 1)).ConfigureAwait(false) == 1)
                    {
                        header.Add(one[0]);
                        int n = header.Count;
                        if (n >= 4 && header[n - 4] == (byte)CR && header[n - 3] == (byte)LF
                            && header[n - 2] == (byte)CR && header[n - 1] == (byte)LF) break;
                    }

                    string text = Encoding.ASCII.GetString(header.ToArray());
                    long total = _content.LongLength;
                    long start = 0;
                    bool partial = false;
                    foreach (string line in text.Split(new[] { crlf }, StringSplitOptions.None))
                    {
                        if (!line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase)) continue;
                        string spec = line["Range:".Length..].Trim();
                        if (!spec.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) continue;
                        string body = spec["bytes=".Length..];
                        int dash = body.IndexOf('-');
                        if (dash > 0 && long.TryParse(body[..dash], out long parsed) && parsed < total)
                        {
                            start = parsed;
                            partial = true;
                        }
                    }

                    long length = total - start;
                    var head = new StringBuilder();
                    head.Append(partial ? "HTTP/1.1 206 Partial Content" : "HTTP/1.1 200 OK").Append(crlf);
                    head.Append("Accept-Ranges: bytes").Append(crlf);
                    head.Append("Content-Type: video/mp4").Append(crlf);
                    head.Append("Content-Length: ").Append(length).Append(crlf);
                    if (partial) head.Append("Content-Range: bytes ").Append(start).Append('-').Append(total - 1).Append('/').Append(total).Append(crlf);
                    head.Append("Connection: close").Append(crlf).Append(crlf);

                    await stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString())).ConfigureAwait(false);
                    await stream.WriteAsync(_content.AsMemory((int)start, (int)length)).ConfigureAwait(false);
                    await stream.FlushAsync().ConfigureAwait(false);
                }
            }
            catch
            {
                // 连接被对端关闭属正常路径。
            }
        }
    }

    /// <summary>承载一次异步读字节数的 IUnknown（作为 MFCreateAsyncResult 的对象参数）。</summary>
    private sealed unsafe class ProbeReadObject
    {
        private static readonly Guid IID_IUnknown = new("00000000-0000-0000-c000-000000000046");
        private static readonly IntPtr* Vtbl = CreateVtbl();
        private static readonly ConcurrentDictionary<IntPtr, ProbeReadObject> Registry = new();

        private int _refCount = 1;

        public ProbeReadObject(uint bytesRead)
        {
            BytesRead = bytesRead;
            ComObject = Marshal.AllocHGlobal(IntPtr.Size);
            *(IntPtr*)ComObject = (IntPtr)Vtbl;
            Registry[ComObject] = this;
        }

        public IntPtr ComObject { get; }

        public uint BytesRead { get; }

        public static ProbeReadObject? Lookup(IntPtr self) => Registry.TryGetValue(self, out var v) ? v : null;

        public void Release()
        {
            if (Interlocked.Decrement(ref _refCount) == 0) Registry.TryRemove(ComObject, out _);
        }

        private static IntPtr* CreateVtbl()
        {
            var vtbl = (IntPtr*)Marshal.AllocHGlobal(3 * IntPtr.Size);
            vtbl[0] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&QueryInterface;
            vtbl[1] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&AddRef;
            vtbl[2] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&Release;
            return vtbl;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int QueryInterface(IntPtr self, Guid* riid, IntPtr* ppv)
        {
            if (ppv == null || riid == null) return E_INVALIDARG;
            if (*riid == IID_IUnknown)
            {
                *ppv = self;
                var s = Lookup(self);
                if (s is not null) Interlocked.Increment(ref s._refCount);
                return S_OK;
            }
            *ppv = IntPtr.Zero;
            return E_NOINTERFACE;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static uint AddRef(IntPtr self)
        {
            var s = Lookup(self);
            return s is null ? 1u : (uint)Interlocked.Increment(ref s._refCount);
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static uint Release(IntPtr self)
        {
            var s = Lookup(self);
            if (s is null) return 1;
            return (uint)Math.Max(Interlocked.Decrement(ref s._refCount), 0);
        }
    }
}
