using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Hydrotronics.Application.Devices;
using Hydrotronics.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hydrotronics.Infrastructure.Devices;

public sealed class Esp8266Client(HttpClient http, ILogger<Esp8266Client>? logger = null) : IDeviceGateway
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly ILogger _logger = logger ?? NullLogger<Esp8266Client>.Instance;

    public async Task<DevicePollResult> PollAsync(DeviceEndpoint endpoint, CancellationToken cancellationToken)
    {
        try
        {
            using var statusResponse = await SendAsync(endpoint, "/api/status", cancellationToken);
            if (!statusResponse.IsSuccessStatusCode)
            {
                // A node that answers /api/status stays on /api/sensors. The research sketch's
                // /getdata temperature is Celsius, so that route is only for a status API that
                // is not there. 404, 405, and 501 say the route is absent. This board answers
                // 500 with an empty body for every path it does not serve, including /api/status.
                // A 500 that carries a body is a handler that failed, not a missing route.
                // Relays never switch. Timeouts and connection errors never switch.
                if (IsClimate(endpoint.Role) && await StatusRouteMissingAsync(statusResponse, cancellationToken))
                {
                    return await PollGetDataAsync(endpoint, cancellationToken);
                }

                throw new HttpRequestException(
                    $"GET /api/status returned {(int)statusResponse.StatusCode}.",
                    null,
                    statusResponse.StatusCode);
            }

            var status = await statusResponse.Content.ReadFromJsonAsync<StatusPayload>(Json, cancellationToken)
                ?? throw new JsonException("Empty response from /api/status.");
            List<WireReading> readings = [];
            if (IsClimate(endpoint.Role))
            {
                var sensors = await GetAsync<SensorPayload>(endpoint, "/api/sensors", cancellationToken);
                readings = sensors.Readings ?? [];
            }

            return new DevicePollResult(
                true,
                status.Firmware,
                status.Mac,
                status.UptimeSec,
                status.Rssi,
                status.Ip,
                readings,
                status.Relays ?? [],
                null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            if (cancellationToken.IsCancellationRequested && ex is OperationCanceledException)
            {
                throw;
            }

            return DevicePollResult.Failed(ex.Message);
        }
    }

    private async Task<DevicePollResult> PollGetDataAsync(DeviceEndpoint endpoint, CancellationToken cancellationToken)
    {
        try
        {
            var payload = await GetAsync<GetDataPayload>(endpoint, "/getdata", cancellationToken);
            return new DevicePollResult(true, null, null, null, null, null, GetDataAdapter.ToReadings(payload), [], null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            if (cancellationToken.IsCancellationRequested && ex is OperationCanceledException)
            {
                throw;
            }

            return DevicePollResult.Failed(ex.Message);
        }
    }

    private static bool IsClimate(DeviceRole role) => role is DeviceRole.SensorNode or DeviceRole.Combined;

    private static async Task<bool> StatusRouteMissingAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
        {
            return true;
        }

        if (response.StatusCode != HttpStatusCode.InternalServerError)
        {
            return false;
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        return string.IsNullOrWhiteSpace(body);
    }

    public async Task<RelayCommandResult> SetRelayAsync(DeviceEndpoint endpoint, int relay, bool on, int? durationSeconds, CancellationToken cancellationToken)
    {
        try
        {
            var payload = new RelayCommandPayload(on, durationSeconds is > 0 ? durationSeconds : null);
            using var request = new HttpRequestMessage(HttpMethod.Post, Combine(endpoint.Host, $"/api/relay/{relay}"))
            {
                Content = JsonBody(payload)
            };
            request.Headers.TryAddWithoutValidation("X-Device-Key", endpoint.DeviceKey);
            using var response = await http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var body = await ReadBodyAsync(response, cancellationToken);
                var error = FormatHttpError("Relay command", (int)response.StatusCode, body);
                _logger.LogWarning(
                    "ESP POST /api/relay/{Relay} to {Host} returned {Status}: {Body}",
                    relay,
                    endpoint.Host,
                    (int)response.StatusCode,
                    body);
                return new RelayCommandResult(false, on, error);
            }

            var relays = await ReadRelaysAsync(response, cancellationToken);
            var reported = relays.FirstOrDefault(item => item.Index == relay);
            return new RelayCommandResult(true, reported?.On ?? on, null, relays);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            if (cancellationToken.IsCancellationRequested && ex is OperationCanceledException)
            {
                throw;
            }

            return new RelayCommandResult(false, on, ex.Message);
        }
    }

    internal static StringContent JsonBody<T>(T payload)
    {
        var json = JsonSerializer.Serialize(payload, Json);
        var content = new StringContent(json, Encoding.UTF8);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return content;
    }

    internal static async Task<IReadOnlyList<RelayWire>> ReadRelaysAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        return ParseRelays(json);
    }

    public static IReadOnlyList<RelayWire> ParseRelays(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                return ReadRelayArray(root);
            }

            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("relays", out var relays) && relays.ValueKind == JsonValueKind.Array)
            {
                return ReadRelayArray(relays);
            }
        }
        catch (JsonException)
        {
            return [];
        }

        return [];
    }

    private static List<RelayWire> ReadRelayArray(JsonElement relays)
    {
        var list = new List<RelayWire>();
        foreach (var item in relays.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var channel = ReadInt(item, "channel") ?? ReadInt(item, "n");
            if (channel is null || !item.TryGetProperty("on", out var onElement) || onElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                continue;
            }

            list.Add(new RelayWire(
                channel.Value,
                onElement.GetBoolean(),
                ReadInt(item, "remainingSec"),
                item.TryGetProperty("reason", out var reason) && reason.ValueKind == JsonValueKind.String ? reason.GetString() : null,
                item.TryGetProperty("mismatch", out var mismatch) && mismatch.ValueKind is JsonValueKind.True or JsonValueKind.False ? mismatch.GetBoolean() : null,
                ReadInt(item, "channel")));
        }

        return list;
    }

    private static int? ReadInt(JsonElement item, string name)
        => item.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : null;

    private async Task<T> GetAsync<T>(DeviceEndpoint endpoint, string path, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(endpoint, path, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"GET {path} returned {(int)response.StatusCode}.", null, response.StatusCode);
        }

        var body = await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken);
        return body ?? throw new JsonException($"Empty response from {path}.");
    }

    private async Task<HttpResponseMessage> SendAsync(DeviceEndpoint endpoint, string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Combine(endpoint.Host, path));
        request.Headers.TryAddWithoutValidation("X-Device-Key", endpoint.DeviceKey);
        return await http.SendAsync(request, cancellationToken);
    }

    internal static Uri Combine(string host, string path)
    {
        var normalized = DeviceHost.ForRequest(host);
        var baseUri = normalized.EndsWith('/') ? normalized : normalized + "/";
        return new Uri(new Uri(baseUri), path.TrimStart('/'));
    }

    private static async Task<string> ReadBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(body))
        {
            return "";
        }

        var trimmed = body.Trim();
        return trimmed.Length <= 300 ? trimmed : trimmed[..300];
    }

    private static string FormatHttpError(string action, int status, string body)
        => string.IsNullOrWhiteSpace(body) ? $"{action} returned {status}." : $"{action} returned {status}: {body}";
}
