using System.Text.Json;
using Hydrotronics.Application.Alerts;
using Hydrotronics.Application.Devices;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Seed;

namespace Hydrotronics.Tests;

public class SensorFaultRateTests
{
    private static readonly SensorFaultPolicy Policy = LoadPolicy();

    [Fact]
    public void PolicyKeepsTemperatureAtOneDegreePerMinuteAndHumidityWithoutARate()
    {
        Assert.Equal(1.0, Policy.RateFor(SensorMetric.Temperature));
        Assert.Null(Policy.RateFor(SensorMetric.Humidity));
        Assert.Null(Policy.RateFor(SensorMetric.SolutionTemperature));
        Assert.Null(Policy.RateFor(SensorMetric.AirQuality));
        Assert.Equal(0.3, Policy.RateFor(SensorMetric.Ph));
        Assert.Equal(0.3, Policy.RateFor(SensorMetric.Ec));
        Assert.Equal(0.3, Policy.RateFor(SensorMetric.DrainEc));
        Assert.Equal(500, Policy.RateFor(SensorMetric.Co2));
        var humidity = Policy.PlausibleFor(SensorMetric.Humidity);
        Assert.Equal(1, humidity.Min);
        Assert.Equal(100, humidity.Max);
    }

    [Fact]
    public void FiveSecondFahrenheitTicksStayValid()
    {
        var low = GetDataAdapter.FahrenheitToCelsius(74.5);
        var high = GetDataAdapter.FahrenheitToCelsius(74.7);
        Assert.Equal(23.611, low, 3);
        Assert.Equal(23.722, high, 3);
        var naivePerMinute = Math.Abs(high - low) / (5d / 60d);
        Assert.True(naivePerMinute > Policy.RateFor(SensorMetric.Temperature));

        var start = new DateTimeOffset(2026, 6, 15, 18, 0, 0, TimeSpan.Zero);
        Assert.Null(Detect(SensorMetric.Temperature, 0, 50, new SamplePoint(start, low), new SamplePoint(start.AddSeconds(5), high)));
        Assert.Null(Detect(SensorMetric.Temperature, 0, 50, new SamplePoint(start, high), new SamplePoint(start.AddSeconds(5), low)));
        Assert.False(SensorFaultDetector.IsImplausibleRate(start, low, start.AddSeconds(5), high, 1));
    }

    [Fact]
    public void AMinuteOfQuantizationTicksStaysValid()
    {
        var low = GetDataAdapter.FahrenheitToCelsius(74.5);
        var high = GetDataAdapter.FahrenheitToCelsius(74.7);
        var start = new DateTimeOffset(2026, 6, 15, 18, 0, 0, TimeSpan.Zero);
        var samples = Enumerable.Range(0, 13)
            .Select(step => new SamplePoint(start.AddSeconds(5 * step), step % 2 == 0 ? low : high))
            .ToArray();

        Assert.Null(Detect(SensorMetric.Temperature, 0, 50, samples));
    }

    [Fact]
    public void ImpossibleTemperatureJumpAndOutOfRangeStillFault()
    {
        var low = GetDataAdapter.FahrenheitToCelsius(74.5);
        var start = new DateTimeOffset(2026, 6, 15, 18, 0, 0, TimeSpan.Zero);
        Assert.Equal(SensorFaultKind.RateOfChange, Detect(SensorMetric.Temperature, 0, 50, new SamplePoint(start, low), new SamplePoint(start.AddSeconds(5), 40)));
        Assert.Equal(SensorFaultKind.RateOfChange, Detect(SensorMetric.Temperature, 0, 50, StableThen(start, low, 40)));

        Assert.Equal(SensorFaultKind.OutOfRange, Detect(SensorMetric.Temperature, 0, 50, new SamplePoint(start, 55)));
        Assert.Equal(SensorFaultKind.OutOfRange, Detect(SensorMetric.Temperature, 0, 50, new SamplePoint(start, -1)));
        Assert.Equal(SensorFaultKind.OutOfRange, Detect(SensorMetric.Temperature, -5, 50, new SamplePoint(start, -6)));
    }

    [Fact]
    public void SustainedRateOverAMinuteStillFaultsAndALegalRiseDoesNot()
    {
        var start = new DateTimeOffset(2026, 6, 15, 18, 0, 0, TimeSpan.Zero);
        Assert.Equal(SensorFaultKind.RateOfChange, Detect(SensorMetric.Temperature, 0, 50, new SamplePoint(start, 20), new SamplePoint(start.AddMinutes(1), 21.2)));
        Assert.Null(Detect(SensorMetric.Temperature, 0, 50, new SamplePoint(start, 20), new SamplePoint(start.AddMinutes(1), 21)));
        Assert.Null(Detect(SensorMetric.Temperature, 0, 50, new SamplePoint(start, 20), new SamplePoint(start.AddMinutes(1), 20.8)));
        Assert.Equal(SensorFaultKind.RateOfChange, Detect(SensorMetric.Temperature, 0, 50, Steps(start, 20, 0.1, 12)));
    }

    [Fact]
    public void HumidityTicksStayValidAndEightyPercentRemainsTheFaultLimit()
    {
        var start = new DateTimeOffset(2026, 6, 15, 18, 0, 0, TimeSpan.Zero);
        Assert.Null(Detect(SensorMetric.Humidity, 20, 80, new SamplePoint(start, 55), new SamplePoint(start.AddSeconds(5), 55.1)));
        Assert.Null(Detect(SensorMetric.Humidity, 20, 80, new SamplePoint(start, 55), new SamplePoint(start.AddSeconds(5), 56)));
        Assert.Null(Detect(SensorMetric.Humidity, 20, 80, new SamplePoint(start, 64), new SamplePoint(start.AddSeconds(5), 65)));
        Assert.Null(Detect(SensorMetric.Humidity, 20, 80, new SamplePoint(start, 80)));
        Assert.Null(Detect(SensorMetric.Humidity, 20, 80, new SamplePoint(start, 20)));
        Assert.Equal(SensorFaultKind.OutOfRange, Detect(SensorMetric.Humidity, 20, 80, new SamplePoint(start, 80.1)));
        Assert.Equal(SensorFaultKind.OutOfRange, Detect(SensorMetric.Humidity, 20, 80, new SamplePoint(start, 19.9)));
    }

    [Fact]
    public void OtherFiveSecondSensorsIgnoreSmallTicksAndStillFaultRealJumps()
    {
        var start = new DateTimeOffset(2026, 6, 15, 18, 0, 0, TimeSpan.Zero);
        Assert.Null(Detect(SensorMetric.Ph, 2, 10, new SamplePoint(start, 6.00), new SamplePoint(start.AddSeconds(5), 6.10)));
        Assert.Equal(SensorFaultKind.RateOfChange, Detect(SensorMetric.Ph, 2, 10, new SamplePoint(start, 6.0), new SamplePoint(start.AddSeconds(5), 6.5)));
        Assert.Equal(SensorFaultKind.OutOfRange, Detect(SensorMetric.Ph, 2, 10, new SamplePoint(start, 11)));

        Assert.Null(Detect(SensorMetric.Ec, 0, 6, new SamplePoint(start, 1.80), new SamplePoint(start.AddSeconds(5), 1.90)));
        Assert.Equal(SensorFaultKind.RateOfChange, Detect(SensorMetric.Ec, 0, 6, new SamplePoint(start, 1.8), new SamplePoint(start.AddSeconds(5), 2.4)));
        Assert.Null(Detect(SensorMetric.DrainEc, 0, 6, new SamplePoint(start, 1.80), new SamplePoint(start.AddSeconds(5), 1.81)));

        Assert.Null(Detect(SensorMetric.Co2, 250, 5000, new SamplePoint(start, 800), new SamplePoint(start.AddSeconds(5), 850)));
        var naiveCo2 = 50d / (5d / 60d);
        Assert.True(naiveCo2 > Policy.RateFor(SensorMetric.Co2));
        Assert.Equal(SensorFaultKind.RateOfChange, Detect(SensorMetric.Co2, 250, 5000, new SamplePoint(start, 800), new SamplePoint(start.AddSeconds(5), 1500)));
        Assert.Equal(SensorFaultKind.OutOfRange, Detect(SensorMetric.Co2, 250, 5000, new SamplePoint(start, 100)));
    }

    private static SensorFaultKind? Detect(SensorMetric metric, double min, double max, params SamplePoint[] samples)
    {
        var current = samples[^1];
        return SensorFaultDetector.Detect(new FaultInput(
            metric,
            current.Value,
            current.At,
            current.At,
            current.At,
            120,
            min,
            max,
            samples,
            false,
            1,
            60,
            Policy.RateFor(metric)));
    }

    private static SamplePoint[] StableThen(DateTimeOffset start, double value, double spike)
    {
        var samples = Enumerable.Range(0, 12)
            .Select(step => new SamplePoint(start.AddSeconds(5 * step), value))
            .ToList();
        samples.Add(new SamplePoint(start.AddMinutes(1), spike));
        return samples.ToArray();
    }

    private static SamplePoint[] Steps(DateTimeOffset start, double origin, double step, int count)
    {
        return Enumerable.Range(0, count + 1)
            .Select(index => new SamplePoint(start.AddSeconds(5 * index), origin + (step * index)))
            .ToArray();
    }

    private static SensorFaultPolicy LoadPolicy()
    {
        using var stream = StageProfileImporter.OpenEmbedded();
        using var document = JsonDocument.Parse(stream);
        return SensorFaultPolicyParser.Parse(document.RootElement.GetProperty("sensor_fault_detection"));
    }
}
