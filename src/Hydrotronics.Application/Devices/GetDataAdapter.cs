namespace Hydrotronics.Application.Devices;

/// <summary>
/// Turns Samual's GET /getdata JSON into the readings the rest of the server already stores.
/// Temperature in that JSON is Fahrenheit. Humidity is already offset on the board.
/// </summary>
public static class GetDataAdapter
{
    public const string DhtReadFailed = "dht read failed";
    public const string WarmingUp = "warming up";
    public const string NotReadYet = "not read yet";
    public const string CountsUnit = "counts";

    public static double FahrenheitToCelsius(double fahrenheit) => (fahrenheit - 32d) * 5d / 9d;

    public static IReadOnlyList<WireReading> ToReadings(GetDataPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return
        [
            Climate("temperature", "C", payload.DhtOk, payload.Temperature, convertFahrenheit: true),
            Climate("humidity", "%", payload.DhtOk, payload.Humidity, convertFahrenheit: false),
            Air(payload)
        ];
    }

    private static WireReading Climate(string metric, string unit, bool? dhtOk, double? value, bool convertFahrenheit)
    {
        if (dhtOk == false || value is not double measured || !double.IsFinite(measured))
        {
            return new WireReading(metric, null, unit, DhtReadFailed);
        }

        var stored = convertFahrenheit ? FahrenheitToCelsius(measured) : measured;
        return new WireReading(metric, stored, unit, null);
    }

    private static WireReading Air(GetDataPayload payload)
    {
        if (payload.AirQualityWarmup == true)
        {
            return new WireReading("air_quality", null, CountsUnit, WarmingUp);
        }

        if (payload.AirQuality is not double counts || !double.IsFinite(counts))
        {
            return new WireReading("air_quality", null, CountsUnit, NotReadYet);
        }

        return new WireReading("air_quality", counts, CountsUnit, null);
    }
}
