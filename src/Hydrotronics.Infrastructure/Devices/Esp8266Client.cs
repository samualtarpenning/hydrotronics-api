using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hydrotronics.Application.Devices;
using Hydrotronics.Domain;

namespace Hydrotronics.Infrastructure.Devices;

public sealed class Esp8266Client(HttpClient http) : IDeviceGateway
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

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
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or NotSupportedException or UriFormatException)
        {
            if (cancellationToken.IsCancellationRequested && ex is TaskCanceledException)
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
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or NotSupportedException)
        {
            if (cancellationToken.IsCancellationRequested && ex is TaskCanceledException)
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
                Content = JsonContent.Create(payload, options: Json)
            };
            request.Headers.TryAddWithoutValidation("X-Device-Key", endpoint.DeviceKey);
            using var response = await http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return new RelayCommandResult(false, on, $"Relay command returned {(int)response.StatusCode}.");
            }

            return new RelayCommandResult(true, on, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            if (cancellationToken.IsCancellationRequested && ex is TaskCanceledException)
            {
                throw;
            }

            return new RelayCommandResult(false, on, ex.Message);
        }
    }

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

    private static Uri Combine(string host, string path)
    {
        var baseUri = host.EndsWith('/') ? host : host + "/";
        return new Uri(new Uri(baseUri), path.TrimStart('/'));
    }
}
