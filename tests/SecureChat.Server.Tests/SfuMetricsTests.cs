using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using SecureChat.Server.Services;

namespace SecureChat.Server.Tests;

public sealed class SfuMetricsTests
{
    [Fact]
    public void TokenService_CreateAdminToken_ContainsRoomListGrant()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["LiveKit:Url"] = "wss://example.invalid:7880",
                ["LiveKit:ApiKey"] = "test-key",
                ["LiveKit:ApiSecret"] = "test-secret"
            })
            .Build();
        var service = new SfuTokenService(configuration);

        var token = service.CreateAdminToken();
        Assert.NotNull(token);
        var parts = token!.Split('.');
        Assert.Equal(3, parts.Length);

        var payloadJson = Encoding.UTF8.GetString(Base64UrlDecode(parts[1]));
        using var document = JsonDocument.Parse(payloadJson);
        var root = document.RootElement;
        Assert.Equal("test-key", root.GetProperty("iss").GetString());
        var video = root.GetProperty("video");
        Assert.True(video.GetProperty("roomList").GetBoolean());
        Assert.True(video.GetProperty("roomAdmin").GetBoolean());
    }

    [Fact]
    public async Task MetricsService_NotConfigured_ReturnsNotConfigured()
    {
        var configuration = new ConfigurationBuilder().Build();
        var tokens = new SfuTokenService(configuration);
        var service = new SfuMetricsService(tokens, NullLogger<SfuMetricsService>.Instance);

        var metrics = await service.GetMetricsAsync();
        Assert.False(metrics.Configured);
        Assert.False(metrics.Reachable);
        Assert.True(metrics.CheckedAtUnixMs > 0);
    }

    [Fact]
    public async Task MetricsService_ParsesRoomsFromTwirpEndpoint()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        try
        {
            var serverTask = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync();
                await using var stream = client.GetStream();
                var buffer = new byte[4096];
                var received = new StringBuilder();
                while (!received.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
                {
                    var read = await stream.ReadAsync(buffer);
                    if (read <= 0) break;
                    received.Append(Encoding.ASCII.GetString(buffer, 0, read));
                }

                const string body = "{\"rooms\":[" +
                    "{\"sid\":\"RM_1\",\"name\":\"call-a\",\"numParticipants\":3,\"numPublishers\":2,\"activeRecording\":true}," +
                    "{\"sid\":\"RM_2\",\"name\":\"call-b\",\"num_participants\":2,\"num_publishers\":1}]}";
                var bytes = Encoding.UTF8.GetBytes(body);
                var header = "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\n" +
                    $"Content-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(header));
                await stream.WriteAsync(bytes);
                await stream.FlushAsync();
            });

            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["LiveKit:Url"] = "wss://example.invalid:7880",
                    ["LiveKit:ApiKey"] = "test-key",
                    ["LiveKit:ApiSecret"] = "test-secret",
                    ["LiveKit:AdminUrl"] = $"http://127.0.0.1:{port}"
                })
                .Build();
            var tokens = new SfuTokenService(configuration);
            var service = new SfuMetricsService(tokens, NullLogger<SfuMetricsService>.Instance);

            var metrics = await service.GetMetricsAsync();
            await serverTask;

            Assert.True(metrics.Configured);
            Assert.True(metrics.Reachable);
            Assert.Equal(2, metrics.ActiveRooms);
            Assert.Equal(5, metrics.ActiveParticipants);
            Assert.Equal(3, metrics.ActivePublishers);
            Assert.Equal(1, metrics.RecordingRooms);
            Assert.True(metrics.LatencyMs >= 0);
            Assert.Null(metrics.Error);
        }
        finally
        {
            listener.Stop();
        }
    }

    private static byte[] Base64UrlDecode(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
        return Convert.FromBase64String(padded);
    }
}
