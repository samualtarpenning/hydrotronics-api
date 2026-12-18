using Hydrotronics.Domain;

namespace Hydrotronics.Application.Devices;

public static class NodeIds
{
    public static string Prefix(DeviceRole role) => role == DeviceRole.RelayNode ? "actuator" : "climate";

    public static string Next(IEnumerable<string?> existing, DeviceRole role)
    {
        var prefix = Prefix(role) + "-";
        var max = 0;
        foreach (var id in existing)
        {
            if (id is null || !id.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            if (int.TryParse(id[prefix.Length..], out var number))
            {
                max = Math.Max(max, number);
            }
        }

        return prefix + (max + 1).ToString("00");
    }

    public static string SensorIdFor(SensorMetric metric, int channel)
    {
        var stem = metric switch
        {
            SensorMetric.Temperature => "dht11",
            SensorMetric.Humidity => "dht11-rh",
            SensorMetric.AirQuality => "mq135",
            _ => metric.ToString().ToLowerInvariant()
        };
        return channel == 0 ? stem + "-01" : $"{stem}-{channel + 1:00}";
    }
}
