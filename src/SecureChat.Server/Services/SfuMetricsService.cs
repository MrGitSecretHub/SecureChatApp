using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using SecureChat.Core.Contracts;

namespace SecureChat.Server.Services;

/// <summary>
/// Получает агрегированные метрики LiveKit SFU через внутренний Twirp API
/// (RoomService.ListRooms). Использует admin-JWT и кэширует ответ на несколько секунд.
/// </summary>
public sealed class SfuMetricsService
{
    private const long CacheMs = 3000;
    private readonly SfuTokenService _sfu;
    private readonly ILogger<SfuMetricsService> _logger;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SfuMetricsDto? _cached;
    private long _cachedAtUnixMs;

    public SfuMetricsService(SfuTokenService sfu, ILogger<SfuMetricsService> logger)
    {
        _sfu = sfu;
        _logger = logger;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
    }

    public async Task<SfuMetricsDto> GetMetricsAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (!_sfu.IsConfigured)
        {
            return new SfuMetricsDto
            {
                Configured = false,
                Reachable = false,
                CheckedAtUnixMs = now
            };
        }

        if (_cached is not null && now - _cachedAtUnixMs < CacheMs)
        {
            return _cached;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (_cached is not null && now - _cachedAtUnixMs < CacheMs)
            {
                return _cached;
            }

            var metrics = await FetchAsync(cancellationToken);
            _cached = metrics;
            _cachedAtUnixMs = now;
            return metrics;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<SfuMetricsDto> FetchAsync(CancellationToken cancellationToken)
    {
        var result = new SfuMetricsDto
        {
            Configured = true,
            Reachable = false,
            CheckedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
        var adminToken = _sfu.CreateAdminToken();
        if (string.IsNullOrWhiteSpace(adminToken))
        {
            result.Error = "SFU admin token unavailable";
            return result;
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            var url = _sfu.AdminUrl.TrimEnd('/') + "/twirp/livekit.RoomService/ListRooms";
            using var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
            using var response = await _http.SendAsync(request, cancellationToken);
            result.LatencyMs = stopwatch.ElapsedMilliseconds;
            if (!response.IsSuccessStatusCode)
            {
                result.Error = $"LiveKit HTTP {(int)response.StatusCode}";
                return result;
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            using var document = JsonDocument.Parse(body);
            result.Reachable = true;
            if (document.RootElement.TryGetProperty("rooms", out var rooms) &&
                rooms.ValueKind == JsonValueKind.Array)
            {
                foreach (var room in rooms.EnumerateArray())
                {
                    result.ActiveRooms++;
                    result.ActiveParticipants += ReadInt(room, "numParticipants", "num_participants");
                    result.ActivePublishers += ReadInt(room, "numPublishers", "num_publishers");
                    if (room.TryGetProperty("activeRecording", out var activeRecording) &&
                        activeRecording.ValueKind == JsonValueKind.True ||
                        room.TryGetProperty("active_recording", out activeRecording) &&
                        activeRecording.ValueKind == JsonValueKind.True)
                    {
                        result.RecordingRooms++;
                    }
                }
            }
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            result.LatencyMs = stopwatch.ElapsedMilliseconds;
            result.Reachable = false;
            result.Error = "SFU unavailable";
            _logger.LogWarning("SFU metrics request failed: {Error}", ex.GetType().Name);
            return result;
        }
    }

    private static int ReadInt(JsonElement room, params string[] names)
    {
        foreach (var name in names)
        {
            if (!room.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number)
            {
                continue;
            }
            if (value.TryGetInt32(out var number))
            {
                return Math.Max(0, number);
            }
            if (value.TryGetInt64(out var longNumber))
            {
                return (int)Math.Clamp(longNumber, 0, int.MaxValue);
            }
        }
        return 0;
    }
}
