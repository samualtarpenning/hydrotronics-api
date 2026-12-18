using System.Text.Json.Serialization;

namespace Hydrotronics.Application.Devices;

public sealed record WireReading(
    [property: JsonPropertyName("metric")] string? Metric,
    [property: JsonPropertyName("value")] double? Value,
    [property: JsonPropertyName("unit")] string? Unit,
    [property: JsonPropertyName("error")] string? Error);

public sealed record SensorPayload(
    [property: JsonPropertyName("readings")] List<WireReading>? Readings);

/// <summary>
/// Body of GET /getdata on the board that does not serve /api/status or /api/sensors.
/// Temperature in this document is Fahrenheit.
/// </summary>
public sealed record GetDataPayload(
    [property: JsonPropertyName("temperature")] double? Temperature,
    [property: JsonPropertyName("humidity")] double? Humidity,
    [property: JsonPropertyName("airQuality")] double? AirQuality,
    [property: JsonPropertyName("airQualityUnit")] string? AirQualityUnit,
    [property: JsonPropertyName("airQualityWarmup")] bool? AirQualityWarmup,
    [property: JsonPropertyName("dhtOk")] bool? DhtOk);

public sealed record RelayWire(
    [property: JsonPropertyName("n")] int N,
    [property: JsonPropertyName("on")] bool On);

public sealed record StatusPayload(
    [property: JsonPropertyName("firmware")] string? Firmware,
    [property: JsonPropertyName("mac")] string? Mac,
    [property: JsonPropertyName("uptimeSec")] long? UptimeSec,
    [property: JsonPropertyName("freeHeap")] long? FreeHeap,
    [property: JsonPropertyName("rssi")] int? Rssi,
    [property: JsonPropertyName("ip")] string? Ip,
    [property: JsonPropertyName("relays")] List<RelayWire>? Relays);

public sealed record RelayCommandPayload(
    [property: JsonPropertyName("on")] bool On,
    [property: JsonPropertyName("durationSec")] int? DurationSec);

public sealed record HeartbeatPayload(
    [property: JsonPropertyName("firmware")] string? Firmware,
    [property: JsonPropertyName("mac")] string? Mac,
    [property: JsonPropertyName("uptimeSec")] long? UptimeSec,
    [property: JsonPropertyName("freeHeap")] long? FreeHeap,
    [property: JsonPropertyName("ip")] string? Ip,
    [property: JsonPropertyName("rssi")] int? Rssi);

public sealed record DeviceEndpoint(Guid Id, Hydrotronics.Domain.DeviceRole Role, string Host, string DeviceKey);

public sealed record DevicePollResult(
    bool Success,
    string? Firmware,
    string? Mac,
    long? UptimeSeconds,
    int? Rssi,
    string? Ip,
    IReadOnlyList<WireReading> Readings,
    IReadOnlyList<RelayWire> Relays,
    string? Error)
{
    public static DevicePollResult Failed(string error) => new(false, null, null, null, null, null, [], [], error);
}

public sealed record RelayCommandResult(bool Success, bool On, string? Error);

public interface IDeviceGateway
{
    Task<DevicePollResult> PollAsync(DeviceEndpoint endpoint, CancellationToken cancellationToken);
    Task<RelayCommandResult> SetRelayAsync(DeviceEndpoint endpoint, int relay, bool on, int? durationSeconds, CancellationToken cancellationToken);
}
