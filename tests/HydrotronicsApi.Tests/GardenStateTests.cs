using HydrotronicsApi.Garden;
using Microsoft.Data.Sqlite;

namespace HydrotronicsApi.Tests;

public sealed class GardenStateTests : IDisposable
{
    private readonly string _directory;

    public GardenStateTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "hydro-state-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void Pump_light_and_readings_survive_a_restart()
    {
        var path = Path.Combine(_directory, "garden.db");
        var options = new GardenOptions { Simulate = false, CapacityLiters = 18 };
        string? publishedPump = "unset";
        string? publishedLight = null;
        bool? publishedOn = null;

        using (var engine = new GardenEngine(options, path))
        {
            engine.PumpChanged += levelId => publishedPump = levelId;
            engine.LightChanged += (levelId, on) =>
            {
                publishedLight = levelId;
                publishedOn = on;
            };

            var watered = engine.Water("base");
            Assert.NotNull(watered);
            Assert.True(watered.Reservoir.PumpOn);
            Assert.Equal("Base", watered.Reservoir.PumpTargetName);
            Assert.Equal("base", publishedPump);

            var lit = engine.SetLight("crown", true);
            Assert.NotNull(lit);
            Assert.True(lit.Levels.Single(level => level.Id == "crown").LightOn);
            Assert.Equal("crown", publishedLight);
            Assert.Equal(true, publishedOn);

            var stopped = engine.StopPump();
            Assert.False(stopped.Reservoir.PumpOn);
            Assert.Null(publishedPump);
            engine.Water("mid");
        }

        using (var again = new GardenEngine(options, path))
        {
            var snapshot = again.Snapshot();
            Assert.True(snapshot.Reservoir.PumpOn);
            Assert.Equal("Mid", snapshot.Reservoir.PumpTargetName);
            Assert.True(snapshot.Levels.Single(level => level.Id == "mid").Watering);
            Assert.True(snapshot.Levels.Single(level => level.Id == "crown").LightOn);
            Assert.True(snapshot.Levels.Single(level => level.Id == "mid").LightOn);
            Assert.Equal(78, snapshot.Levels.Single(level => level.Id == "crown").Moisture, 3);
        }

        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var readings = connection.CreateCommand();
        readings.CommandText = "SELECT COUNT(*) FROM readings";
        var count = (long)readings.ExecuteScalar()!;
        Assert.True(count >= 5, $"expected seeded readings, found {count}");

        using var pump = connection.CreateCommand();
        pump.CommandText = "SELECT pump_level_id FROM reservoir_state WHERE id = 1";
        Assert.Equal("mid", pump.ExecuteScalar() as string);
    }

    [Fact]
    public void Unknown_pocket_is_rejected_and_a_quiet_board_is_down()
    {
        var path = Path.Combine(_directory, "quiet.db");
        using var engine = new GardenEngine(
            new GardenOptions { Simulate = false, NodeOfflineAfterSeconds = 30 },
            path);

        Assert.Null(engine.Water("attic"));
        Assert.Null(engine.SetLight("nope", true));

        engine.ApplyTowerMoisture(
            new Dictionary<string, double> { ["crown"] = 40 },
            DateTimeOffset.UtcNow.AddMinutes(-5));

        var snapshot = engine.Snapshot();
        var tower = snapshot.Nodes.Single(node => node.Id == "tower");
        Assert.False(tower.Online);
        Assert.Contains("No report", tower.Status, StringComparison.Ordinal);
        Assert.Equal(40, snapshot.Levels.Single(level => level.Id == "crown").Moisture, 3);
        Assert.True(snapshot.Nodes.Single(node => node.Id == "lights").Online);
    }

    [Fact]
    public void Simulation_moves_moisture_until_the_tower_reports()
    {
        var path = Path.Combine(_directory, "sim.db");
        using var engine = new GardenEngine(new GardenOptions { Simulate = false }, path);
        var start = engine.Snapshot().Levels.Single(level => level.Id == "crown").Moisture;
        engine.TickSimulation(DateTimeOffset.UtcNow);
        var moved = engine.Snapshot().Levels.Single(level => level.Id == "crown").Moisture;
        Assert.NotEqual(start, moved);

        engine.ApplyTowerMoisture(
            new Dictionary<string, double>
            {
                ["crown"] = 50,
                ["upper"] = 50,
                ["mid"] = 50,
                ["base"] = 50,
            },
            DateTimeOffset.UtcNow);
        engine.TickSimulation(DateTimeOffset.UtcNow);
        Assert.Equal(50, engine.Snapshot().Levels.Single(level => level.Id == "crown").Moisture, 3);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
