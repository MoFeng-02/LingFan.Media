namespace LingFan.Media.Renderers.D3D11;

// GPU 帧源资源同步职责段。Present 分部在交换链提交前调用。
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed partial class D3D11Renderer
{
    /// <summary>等待本帧源纹理的显存内拷贝与采样命令完成。</summary>
    /// <remarks>Present 返回即由管线释放借用帧；等待必须在返回前完成，避免解码池过早复写切片。</remarks>
    private void WaitForGpuFrameDone()
    {
        _gpuFrameDoneQuery ??= _device.CreateQuery(new QueryDescription(QueryType.Event));
        _context.End(_gpuFrameDoneQuery);
        while (_context.GetData<IntPtr>(_gpuFrameDoneQuery, AsyncGetDataFlags.None) == IntPtr.Zero)
        {
            var reason = _device.DeviceRemovedReason;
            if (reason.Failure)
                ThrowIfDeviceLost(reason, "等待 GPU 帧完成");
            Thread.Yield();
        }
    }
}
