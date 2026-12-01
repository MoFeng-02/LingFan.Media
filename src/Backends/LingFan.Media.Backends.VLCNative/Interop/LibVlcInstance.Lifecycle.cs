using System.Reflection;
using System.Runtime.InteropServices;

namespace LingFan.Media.Backends.VLCNative.Interop;

// LibVlcInstance 的 生命周期段（Dispose）（部分类，由 LibVlcInstance.cs 按职责拆分，编译期等价）。
public sealed partial class LibVlcInstance
{
    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        if (_handle != IntPtr.Zero)
        {
            LibVlcNative.libvlc_release(_handle);
            _handle = IntPtr.Zero;
        }
    }
}
