using System.Runtime.Versioning;

namespace LingFan.Media.Outputs.Shared.Com;

/// <summary>
/// COM 单元初始化（ole32 P/Invoke，Windows COM 组件共用）。
/// </summary>
/// <remarks>
/// <para>PreserveSig=true（默认）——必须保留 HRESULT 返回值：
/// <see cref="RPC_E_CHANGED_MODE"/> 是失败 HRESULT 但需要特殊处理（不抛异常而是跳过 CoUninitialize），
/// PreserveSig=false 会让 marshaler 自动抛 COMException，导致该分支不可达。</para>
/// <para>AOT 兼容：源生成 <see cref="LibraryImportAttribute"/>，无运行时封送代码生成。</para>
/// </remarks>
[SupportedOSPlatform("windows")]
public static partial class ComApartment
{
    /// <summary>COINIT_MULTITHREADED：多线程单元，COM 对象可跨线程访问。</summary>
    public const uint COINIT_MULTITHREADED = 0x0;

    /// <summary>COINIT_APARTMENTTHREADED：单线程单元。</summary>
    public const uint COINIT_APARTMENTTHREADED = 0x2;

    /// <summary>RPC_E_CHANGED_MODE：线程已初始化为不同的 COM 单元模式。</summary>
    public const int RPC_E_CHANGED_MODE = unchecked((int)0x80010106);

    /// <summary>初始化当前线程的 COM 单元（返回 HRESULT，调用方自行处理 RPC_E_CHANGED_MODE）。</summary>
    /// <param name="pvReserved">保留参数，传 <see cref="IntPtr.Zero"/>。</param>
    /// <param name="dwCoInit">单元模式（COINIT_*）。</param>
    /// <returns>HRESULT。</returns>
    [LibraryImport("ole32.dll")]
    public static partial int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

    /// <summary>反初始化当前线程的 COM 单元（须与成功的 CoInitializeEx 配对）。</summary>
    [LibraryImport("ole32.dll")]
    public static partial void CoUninitialize();
}