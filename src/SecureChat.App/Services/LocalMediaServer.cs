using System.Net;
using System.Net.Sockets;
using System.Text;

namespace SecureChat.App.Services;

/// <summary>
/// Локальный loopback HTTP-сервер для встроенного медиаплеера: отдаёт HTML-страницу
/// и файл с поддержкой Range-запросов (перемотка), без base64 data-URI и ограничения 8 МБ.
/// </summary>
public sealed class LocalMediaServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly string _filePath;
    private readonly string _mime;
    private string _html = string.Empty;
    private bool _started;

    public LocalMediaServer(string filePath, string mime)
    {
        _filePath = filePath;
        _mime = string.IsNullOrWhiteSpace(mime) ? "application/octet-stream" : mime;
        _listener = new TcpListener(IPAddress.Loopback, 0);
    }

    public string BaseUrl { get; private set; } = string.Empty;
    public string PageUrl => BaseUrl + "/";
    public string MediaUrl => BaseUrl + "/media";

    public void SetHtml(string html) => _html = html;

    public void Start()
    {
        if (_started) return;
        _started = true;
        _listener.Start();
        var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        BaseUrl = $"http://127.0.0.1:{port}";
        _ = AcceptLoopAsync();
    }

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                _ = HandleClientAsync(client);
            }
        }
        catch
        {
            // Сервер остановлен.
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                await using var stream = client.GetStream();
                var buffer = new byte[8192];
                var length = 0;
                while (length < buffer.Length)
                {
                    var read = await stream.ReadAsync(buffer.AsMemory(length, buffer.Length - length), _cts.Token);
                    if (read == 0) break;
                    length += read;
                    var text = Encoding.ASCII.GetString(buffer, 0, length);
                    if (text.Contains("\r\n\r\n", StringComparison.Ordinal)) break;
                }

                var request = Encoding.ASCII.GetString(buffer, 0, length);
                var lines = request.Split('\n');
                var firstLine = lines.FirstOrDefault()?.Trim() ?? string.Empty;
                var parts = firstLine.Split(' ');
                var method = parts.Length > 0 ? parts[0].ToUpperInvariant() : "GET";
                var path = parts.Length > 1 ? parts[1] : "/";
                var rangeHeader = lines
                    .FirstOrDefault(line => line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase))?
                    .Substring(6).Trim();

                if (path.StartsWith("/media", StringComparison.OrdinalIgnoreCase))
                {
                    await ServeMediaAsync(stream, method, rangeHeader);
                }
                else
                {
                    await ServeHtmlAsync(stream, method);
                }
            }
            catch
            {
                // Клиент закрыл соединение или сервер остановлен.
            }
        }
    }

    private async Task ServeHtmlAsync(NetworkStream stream, string method)
    {
        var body = Encoding.UTF8.GetBytes(_html);
        var header = Encoding.ASCII.GetBytes(
            "HTTP/1.1 200 OK\r\n" +
            "Content-Type: text/html; charset=utf-8\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            "Cache-Control: no-store\r\n" +
            "Connection: close\r\n\r\n");
        await stream.WriteAsync(header, _cts.Token);
        if (method != "HEAD")
        {
            await stream.WriteAsync(body, _cts.Token);
        }
        await stream.FlushAsync(_cts.Token);
    }

    private async Task ServeMediaAsync(NetworkStream stream, string method, string? rangeHeader)
    {
        if (!File.Exists(_filePath))
        {
            await WriteSimpleResponseAsync(stream, "404 Not Found", "text/plain", "Not found");
            return;
        }

        await using var file = new FileStream(
            _filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
            bufferSize: 64 * 1024, useAsync: true);
        var total = file.Length;
        long start = 0;
        long end = total > 0 ? total - 1 : 0;
        var partial = false;

        if (!string.IsNullOrWhiteSpace(rangeHeader) && rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            var spec = rangeHeader[6..].Split(',')[0].Trim();
            var dash = spec.IndexOf('-');
            if (dash >= 0)
            {
                var startPart = spec[..dash].Trim();
                var endPart = spec[(dash + 1)..].Trim();
                if (startPart.Length == 0 && long.TryParse(endPart, out var suffix))
                {
                    start = Math.Max(0, total - suffix);
                    end = total - 1;
                    partial = true;
                }
                else if (long.TryParse(startPart, out var rangeStart))
                {
                    start = rangeStart;
                    if (endPart.Length > 0 && long.TryParse(endPart, out var rangeEnd))
                    {
                        end = Math.Min(rangeEnd, total - 1);
                    }
                    else
                    {
                        end = total - 1;
                    }
                    partial = true;
                }
            }
            if (total <= 0 || start < 0 || start >= total || end < start)
            {
                var errorHeader = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 416 Range Not Satisfiable\r\n" +
                    $"Content-Range: bytes */{total}\r\n" +
                    "Content-Length: 0\r\n" +
                    "Connection: close\r\n\r\n");
                await stream.WriteAsync(errorHeader, _cts.Token);
                await stream.FlushAsync(_cts.Token);
                return;
            }
        }

        var contentLength = end >= start ? end - start + 1 : 0;
        var headers = new StringBuilder();
        headers.Append(partial ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
        headers.Append($"Content-Type: {_mime}\r\n");
        headers.Append($"Content-Length: {contentLength}\r\n");
        headers.Append("Accept-Ranges: bytes\r\n");
        if (partial)
        {
            headers.Append($"Content-Range: bytes {start}-{end}/{total}\r\n");
        }
        headers.Append("Cache-Control: no-store\r\n");
        headers.Append("Connection: close\r\n\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(headers.ToString()), _cts.Token);

        if (method != "HEAD" && contentLength > 0)
        {
            file.Seek(start, SeekOrigin.Begin);
            var buffer = new byte[64 * 1024];
            var remaining = contentLength;
            while (remaining > 0)
            {
                var toRead = (int)Math.Min(buffer.Length, remaining);
                var read = await file.ReadAsync(buffer.AsMemory(0, toRead), _cts.Token);
                if (read <= 0) break;
                await stream.WriteAsync(buffer.AsMemory(0, read), _cts.Token);
                remaining -= read;
            }
        }
        await stream.FlushAsync(_cts.Token);
    }

    private async Task WriteSimpleResponseAsync(NetworkStream stream, string status, string contentType, string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var header = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status}\r\nContent-Type: {contentType}\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(header, _cts.Token);
        await stream.WriteAsync(bytes, _cts.Token);
        await stream.FlushAsync(_cts.Token);
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }
        _cts.Dispose();
    }
}
