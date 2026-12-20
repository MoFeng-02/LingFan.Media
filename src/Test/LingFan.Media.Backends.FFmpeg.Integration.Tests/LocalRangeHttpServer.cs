using System.Net;
using System.Net.Sockets;
using System.Text;

namespace LingFan.Media.Backends.FFmpeg.Integration.Tests;

/// <summary>
/// 本机回环上的最小 HTTP/1.1 媒体服务：支持/忽略 Range 两种模式，供网络源集成测试使用。
/// 仅监听 <c>127.0.0.1</c> 的临时端口，按请求返回整文件或 <c>bytes=start-end</c> 片段，并记录请求供断言。
/// </summary>
internal sealed class LocalRangeHttpServer : IAsyncDisposable
{
    private readonly byte[] _body;
    private readonly string _contentType;
    private readonly bool _supportsRange;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;
    private readonly List<RequestRecord> _requests = new();
    private readonly object _sync = new();

    /// <summary>服务器媒体 URL（<c>http://127.0.0.1:&lt;临时端口&gt;/media</c>）。</summary>
    public string Url { get; }

    /// <summary>已处理请求的快照（按接收顺序）。响应写出前登记：客户端观察到响应时记录必已存在。</summary>
    public IReadOnlyList<RequestRecord> Requests
    {
        get
        {
            lock (_sync)
                return _requests.ToArray();
        }
    }

    /// <summary>一次已处理请求的记录。</summary>
    /// <param name="Method">HTTP 方法。</param>
    /// <param name="Range">请求中的 Range 头（无则为 null）。</param>
    /// <param name="StatusCode">响应状态码。</param>
    public sealed record RequestRecord(string Method, string? Range, int StatusCode);

    /// <summary>启动本地服务并把指定文件作为响应正文。</summary>
    /// <param name="filePath">媒体文件路径。</param>
    /// <param name="contentType">响应 Content-Type。</param>
    /// <param name="supportsRange">是否宣告并实现字节范围请求（false 时忽略 Range、恒返回 200 整文件）。</param>
    public LocalRangeHttpServer(string filePath, string contentType, bool supportsRange = true)
    {
        _body = File.ReadAllBytes(filePath);
        _contentType = contentType;
        _supportsRange = supportsRange;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        Url = $"http://127.0.0.1:{port}/media";
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            _ = Task.Run(() => HandleClientAsync(client));
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                NetworkStream stream = client.GetStream();
                string? head = await ReadHeadersAsync(stream).ConfigureAwait(false);
                if (head is null)
                    return;

                string[] lines = head.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                string[] requestLine = lines[0].Split(' ');
                string method = requestLine.Length > 0 ? requestLine[0] : string.Empty;
                string? rangeHeader = null;
                for (int i = 1; i < lines.Length; i++)
                {
                    int colon = lines[i].IndexOf(':');
                    if (colon <= 0)
                        continue;
                    string name = lines[i][..colon].Trim();
                    if (name.Equals("Range", StringComparison.OrdinalIgnoreCase))
                        rangeHeader = lines[i][(colon + 1)..].Trim();
                }

                if (!string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase))
                {
                    Record(method, rangeHeader, 405);
                    await WriteResponseAsync(stream, 405, "Method Not Allowed", ReadOnlyMemory<byte>.Empty, null)
                        .ConfigureAwait(false);
                    return;
                }

                long start = 0;
                long end = _body.Length - 1;
                bool partial = false;
                if (_supportsRange && rangeHeader is not null)
                {
                    if (!TryParseRange(rangeHeader, _body.Length, out start, out end))
                    {
                        Record(method, rangeHeader, 416);
                        await WriteResponseAsync(stream, 416, "Range Not Satisfiable", ReadOnlyMemory<byte>.Empty,
                            $"bytes */{_body.Length}").ConfigureAwait(false);
                        return;
                    }
                    partial = true;
                }

                int length = (int)(end - start + 1);
                int status = partial ? 206 : 200;
                // 先登记再写响应：客户端可能收完响应立即断言（记录须已存在），
                // 也可能提前断开使写出抛异常（写后登记会永久丢失该记录）。
                Record(method, rangeHeader, status);
                await WriteResponseAsync(
                    stream,
                    status,
                    partial ? "Partial Content" : "OK",
                    _body.AsMemory((int)start, length),
                    partial ? $"bytes {start}-{end}/{_body.Length}" : null).ConfigureAwait(false);
            }
            catch (IOException)
            {
            }
            catch (SocketException)
            {
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private async Task WriteResponseAsync(
        NetworkStream stream, int status, string reason, ReadOnlyMemory<byte> body, string? contentRange)
    {
        var builder = new StringBuilder();
        builder.Append($"HTTP/1.1 {status} {reason}\r\n");
        builder.Append($"Content-Type: {_contentType}\r\n");
        builder.Append($"Content-Length: {body.Length}\r\n");
        builder.Append("Connection: close\r\n");
        if (_supportsRange)
            builder.Append("Accept-Ranges: bytes\r\n");
        if (contentRange is not null)
            builder.Append($"Content-Range: {contentRange}\r\n");
        builder.Append("\r\n");

        byte[] head = Encoding.ASCII.GetBytes(builder.ToString());
        await stream.WriteAsync(head, _cts.Token).ConfigureAwait(false);
        if (body.Length > 0)
            await stream.WriteAsync(body, _cts.Token).ConfigureAwait(false);
        await stream.FlushAsync(_cts.Token).ConfigureAwait(false);
    }

    private async Task<string?> ReadHeadersAsync(NetworkStream stream)
    {
        var buffer = new byte[4096];
        var builder = new StringBuilder();
        while (builder.Length < 16384)
        {
            int read = await stream.ReadAsync(buffer, _cts.Token).ConfigureAwait(false);
            if (read <= 0)
                return null;
            builder.Append(Encoding.ASCII.GetString(buffer, 0, read));
            string text = builder.ToString();
            int end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (end >= 0)
                return text[..end];
        }
        return null;
    }

    private void Record(string method, string? range, int statusCode)
    {
        lock (_sync)
            _requests.Add(new RequestRecord(method, range, statusCode));
    }

    private static bool TryParseRange(string header, long total, out long start, out long end)
    {
        start = 0;
        end = total - 1;
        const string prefix = "bytes=";
        if (!header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;
        string spec = header[prefix.Length..].Trim();
        int dash = spec.IndexOf('-');
        if (dash < 0)
            return false;
        string from = spec[..dash].Trim();
        string to = spec[(dash + 1)..].Trim();
        if (from.Length == 0)
            return false;
        if (!long.TryParse(from, out start) || start < 0 || start >= total)
            return false;
        if (to.Length == 0)
        {
            end = total - 1;
            return true;
        }
        if (!long.TryParse(to, out end) || end < start)
            return false;
        if (end >= total)
            end = total - 1;
        return true;
    }

    /// <summary>停止监听并释放套接字。</summary>
    /// <returns>释放完成的任务。</returns>
    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        try
        {
            await _acceptLoop.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        _cts.Dispose();
    }
}
