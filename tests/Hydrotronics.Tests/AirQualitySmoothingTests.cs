using Hydrotronics.Application.AirQuality;

namespace Hydrotronics.Tests;

public class AirQualitySmoothingTests
{
    [Fact]
    public void FiveMinuteMedianIgnoresOlderSpikes()
    {
        var service = new AirQualitySmoothingService();
        var sensor = Guid.NewGuid();
        var start = DateTimeOffset.Parse("2026-06-15T12:00:00Z");
        service.Record(sensor, start, 900);
        service.Record(sensor, start.AddMinutes(1), 100);
        service.Record(sensor, start.AddMinutes(2), 110);
        service.Record(sensor, start.AddMinutes(3), 90);
        service.Record(sensor, start.AddMinutes(6), 100);
        service.Record(sensor, start.AddMinutes(7), 120);
        service.Record(sensor, start.AddMinutes(8), 110);

        var snapshot = service.Snapshot(sensor, start.AddMinutes(8));
        Assert.Equal(105, snapshot.SmoothedValue);
        Assert.Equal("Calibrating", snapshot.AdvisoryState);
        Assert.Null(snapshot.Baseline24h);
    }

    [Fact]
    public void BaselineStaysNullUntilSixHoursOfDataExist()
    {
        var service = new AirQualitySmoothingService();
        var sensor = Guid.NewGuid();
        var start = DateTimeOffset.Parse("2026-06-15T00:00:00Z");
        for (var i = 0; i < 12; i++)
        {
            service.Record(sensor, start.AddMinutes(i * 20), 200);
        }

        var early = service.Snapshot(sensor, start.AddHours(5));
        Assert.Null(early.Baseline24h);
        Assert.Equal("Calibrating", early.AdvisoryState);

        service.Record(sensor, start.AddHours(6), 200);
        var ready = service.Snapshot(sensor, start.AddHours(6));
        Assert.Equal(200, ready.Baseline24h);
        Assert.Equal(100, ready.PercentOfBaseline);
        Assert.Equal("Normal", ready.AdvisoryState);
    }

    [Fact]
    public void ElevatedUsesHysteresisAndThreeMinuteHold()
    {
        var service = new AirQualitySmoothingService();
        var sensor = Guid.NewGuid();
        var start = DateTimeOffset.Parse("2026-06-15T00:00:00Z");
        service.Hydrate(Enumerable.Range(0, 24).Select(hour => (sensor, start.AddHours(hour), 100.0)), start.AddHours(23));

        var now = start.AddHours(24);
        service.Record(sensor, now, 120);
        var entered = service.Snapshot(sensor, now);
        Assert.True(entered.PercentOfBaseline >= 110);
        Assert.Equal("Normal", entered.AdvisoryState);

        var held = service.Snapshot(sensor, now.AddMinutes(2));
        Assert.Equal("Normal", held.AdvisoryState);

        var elevated = service.Snapshot(sensor, now.AddMinutes(3));
        Assert.Equal("Elevated", elevated.AdvisoryState);

        service.Record(sensor, now.AddMinutes(4), 108);
        var stillHigh = service.Snapshot(sensor, now.AddMinutes(4));
        Assert.True(stillHigh.PercentOfBaseline >= 107);
        Assert.Equal("Elevated", stillHigh.AdvisoryState);

        service.Record(sensor, now.AddMinutes(10), 100);
        Assert.Equal("Elevated", service.Snapshot(sensor, now.AddMinutes(10)).AdvisoryState);
        Assert.Equal("Elevated", service.Snapshot(sensor, now.AddMinutes(12)).AdvisoryState);
        Assert.Equal("Normal", service.Snapshot(sensor, now.AddMinutes(13)).AdvisoryState);
    }

    [Fact]
    public void HydrateRebuildsMedianFromStoredSamples()
    {
        var service = new AirQualitySmoothingService();
        var sensor = Guid.NewGuid();
        var start = DateTimeOffset.Parse("2026-06-14T00:00:00Z");
        var samples = Enumerable.Range(0, 30).Select(i => (sensor, start.AddHours(i * 0.5), 150.0 + (i % 3)));
        service.Hydrate(samples, start.AddHours(14.5));
        var snapshot = service.Snapshot(sensor, start.AddHours(14.5));
        Assert.NotNull(snapshot.SmoothedValue);
        Assert.NotNull(snapshot.Baseline24h);
        Assert.Equal("Normal", snapshot.AdvisoryState);
    }
}
