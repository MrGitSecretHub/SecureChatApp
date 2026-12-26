using System.Net;
using System.Net.Sockets;
using System.Text;

namespace SecureChat.App.Services;

/// <summary>
/// Мини-сервер на loopback для HTML-страницы WebRTC-звонка.
/// Loopback-адрес даёт WebView безопасный контекст для getUserMedia/WebRTC.
/// </summary>
public sealed class CallPageServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly byte[] _htmlBytes;
    private readonly byte[]? _scriptBytes;
    private readonly byte[]? _workerBytes;
    private bool _started;

    public CallPageServer(string html, byte[]? livekitScript = null, byte[]? e2eeWorker = null)
    {
        _htmlBytes = Encoding.UTF8.GetBytes(html);
        _scriptBytes = livekitScript is { Length: > 0 } ? livekitScript : null;
        _workerBytes = e2eeWorker is { Length: > 0 } ? e2eeWorker : null;
        _listener = new TcpListener(IPAddress.Loopback, 0);
    }

    public string Url { get; private set; } = string.Empty;

    public void Start()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        _listener.Start();
        var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        Url = $"http://127.0.0.1:{port}/";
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
            // Сервер остановлен вместе со страницей звонка.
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
                    if (read == 0)
                    {
                        break;
                    }

                    length += read;
                    var text = Encoding.ASCII.GetString(buffer, 0, length);
                    if (text.Contains("\r\n\r\n", StringComparison.Ordinal))
                    {
                        break;
                    }
                }

                var request = Encoding.ASCII.GetString(buffer, 0, length);
                var firstLine = request.Split('\n').FirstOrDefault()?.Trim() ?? string.Empty;
                var isPage = firstLine.StartsWith("GET / ", StringComparison.Ordinal) ||
                             firstLine.StartsWith("GET /index.html ", StringComparison.Ordinal);
                var isScript = firstLine.StartsWith("GET /livekit.js ", StringComparison.Ordinal);
                var isWorker = firstLine.StartsWith("GET /e2ee-worker.js ", StringComparison.Ordinal);
                byte[] response;
                if ((isScript && _scriptBytes is not null) || (isWorker && _workerBytes is not null))
                {
                    var bytes = isWorker ? _workerBytes! : _scriptBytes!;
                    var header = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 200 OK\r\n" +
                        "Content-Type: application/javascript; charset=utf-8\r\n" +
                        $"Content-Length: {bytes.Length}\r\n" +
                        "Cache-Control: no-store\r\n" +
                        "Connection: close\r\n\r\n");
                    response = new byte[header.Length + bytes.Length];
                    header.CopyTo(response, 0);
                    bytes.CopyTo(response, header.Length);
                }
                else if (isPage)
                {
                    var header = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 200 OK\r\n" +
                        "Content-Type: text/html; charset=utf-8\r\n" +
                        $"Content-Length: {_htmlBytes.Length}\r\n" +
                        "Cache-Control: no-store\r\n" +
                        "Connection: close\r\n\r\n");
                    response = new byte[header.Length + _htmlBytes.Length];
                    header.CopyTo(response, 0);
                    _htmlBytes.CopyTo(response, header.Length);
                }
                else
                {
                    response = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                }

                await stream.WriteAsync(response, _cts.Token);
                await stream.FlushAsync(_cts.Token);
            }
            catch
            {
                // Соединение закрыто.
            }
        }
    }

    public void Dispose()
    {
        try
        {
            _cts.Cancel();
            _listener.Stop();
        }
        catch
        {
            // ignore
        }
        finally
        {
            _cts.Dispose();
        }
    }
}
