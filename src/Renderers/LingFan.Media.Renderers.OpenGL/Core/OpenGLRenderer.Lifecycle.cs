using System;
using System.Threading;
using System.Threading.Tasks;
using LingFan.Media.Abstractions;
using LingFan.Media.Renderers.OpenGL.Context;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Renderers.OpenGL;

// OpenGLRenderer 的清理与释放段（Clear/Dispose/DisposeAsync），部分类，由 OpenGLRenderer.cs 按职责拆分，编译期等价。
public sealed partial class OpenGLRenderer
{
    /// <inheritdoc />
    public void Clear()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_gate)
        {
            if (_disposed || !_attached || _context is null || _shaderPipeline is null) return;

            WithGlCurrent(() =>
            {
                _shaderPipeline!.Clear(_attachedWidth, _attachedHeight);
                _context!.SwapBuffers();
            });
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _deviceContext?.Lifetime.Execute(static () => true);
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;

            if (_context is not null)
                WithGlCurrent(() => _shaderPipeline?.Dispose());
            _shaderPipeline = null;
            _context?.Dispose();
            _context = null;
            _attachedWidth = 0;
            _attachedHeight = 0;
            _attached = false;
            _logger?.LogDebug("OpenGL 渲染器已释放");
        }
        _deviceContext?.Lifetime.Release();
    }

    /// <inheritdoc />
    /// <remarks>
    /// 接口契约：GL 资源释放为快速同步原生调用，无 I/O 可 await。
    /// 委托 <see cref="Dispose"/> + 返回 <see cref="ValueTask.CompletedTask"/>，非伪异步。
    /// </remarks>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
