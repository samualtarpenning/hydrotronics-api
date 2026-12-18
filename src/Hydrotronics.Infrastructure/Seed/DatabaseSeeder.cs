using System.Text.Json;
using Hydrotronics.Application.Devices;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Options;
using Hydrotronics.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hydrotronics.Infrastructure.Seed;

public static class DatabaseSeeder
{
    public static async Task SeedAsync(HydrotronicsDbContext db, HydrotronicsOptions options, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!await db.Stages.AnyAsync(cancellationToken))
        {
            await using var stream = StageProfileImporter.OpenEmbedded();
            await StageProfileImporter.ImportAsync(db, stream, cancellationToken);
        }

        if (!await db.Settings.AnyAsync(cancellationToken))
        {
            var schema = await db.Documents.AsNoTracking().FirstOrDefaultAsync(x => x.Key == "schema", cancellationToken);
            db.Settings.Add(new GrowSettings
            {
                ActiveStageKey = "vegetative",
                CultivarType = CultivarType.DayNeutral,
                TimeZoneId = "America/Chicago",
                PhotoperiodStart = new TimeOnly(6, 0),
                ProfilesImportedAt = now,
                ProfileSchemaVersion = schema?.Json
            });
            await db.SaveChangesAsync(cancellationToken);
        }

        await StageProfileImporter.RefreshAsync(db, now, cancellationToken);
        if (!options.SeedDemo || !options.IsSimulated || await db.Devices.AnyAsync(cancellationToken))
        {
            await EnsurePhSensorAsync(db, cancellationToken);
            await EnsureIdentityAsync(db, cancellationToken);
            return;
        }

        var created = now;
        var sensor = new Device
        {
            Id = DemoIds.SensorDevice,
            Name = "Tent Sensor",
            Role = DeviceRole.SensorNode,
            Host = options.SensorHost,
            FirmwareVersion = "sim-1.0.0",
            CapabilitiesJson = JsonSerializer.Serialize(new[] { "temperature", "humidity", "ph" }),
            Status = DeviceStatus.Unknown,
            NodeId = "climate-01",
            DeviceKey = options.SensorDeviceKey,
            CreatedAt = created,
            UpdatedAt = created
        };
        sensor.Sensors.Add(new Sensor
        {
            Id = DemoIds.Temperature,
            Name = "Canopy temperature",
            Metric = SensorMetric.Temperature,
            Unit = "C",
            Interface = SensorInterface.Dht11,
            Driver = "DHT11",
            SensorId = "dht11-01",
            Enabled = true,
            Installed = true,
            PhysicalMin = 0,
            PhysicalMax = 50
        });
        sensor.Sensors.Add(new Sensor
        {
            Id = DemoIds.Humidity,
            Name = "Canopy humidity",
            Metric = SensorMetric.Humidity,
            Unit = "%",
            Interface = SensorInterface.Dht11,
            Driver = "DHT11",
            SensorId = "dht11-rh-01",
            Channel = 1,
            Enabled = true,
            Installed = true,
            PhysicalMin = 20,
            PhysicalMax = 80
        });
        sensor.Sensors.Add(PhSensor());

        var relay = new Device
        {
            Id = DemoIds.RelayDevice,
            Name = "Tent Relays",
            Role = DeviceRole.RelayNode,
            Host = options.RelayHost,
            FirmwareVersion = "sim-1.0.0",
            CapabilitiesJson = JsonSerializer.Serialize(new[] { "light", "pump", "fan", "exhaust" }),
            Status = DeviceStatus.Unknown,
            NodeId = "actuator-01",
            DeviceKey = options.RelayDeviceKey,
            CreatedAt = created,
            UpdatedAt = created
        };
        relay.Actuators.Add(Actuator(DemoIds.Light, ActuatorKind.Light, "Lights", 0, null));
        relay.Actuators.Add(Actuator(DemoIds.Pump, ActuatorKind.Pump, "Irrigation pump", 1, 900));
        relay.Actuators.Add(Actuator(DemoIds.Fan, ActuatorKind.Fan, "Circulation fan", 2, null));
        relay.Actuators.Add(Actuator(DemoIds.Exhaust, ActuatorKind.Exhaust, "Exhaust fan", 3, null));

        db.Devices.Add(sensor);
        db.Devices.Add(relay);
        db.Schedules.Add(Photoperiod("Photoperiod lights", DemoIds.Light));
        db.Schedules.Add(Photoperiod("Photoperiod fan", DemoIds.Fan));
        db.Cycles.Add(new CycleTimer
        {
            Id = Guid.NewGuid(),
            Name = "Irrigation cycle",
            ActuatorId = DemoIds.Pump,
            Enabled = true,
            OnSeconds = 180,
            OffSeconds = 180,
            Days = Weekday.All,
            AnchorUtc = created,
            FollowLightWindow = true,
            LinkIrrigationCount = true
        });
        db.Rules.Add(Rule("Day humidity exhaust", DayPhase.Day, SensorMetric.Humidity, "rh_day_pct"));
        db.Rules.Add(Rule("Night humidity exhaust", DayPhase.Night, SensorMetric.Humidity, "rh_night_pct"));
        db.Rules.Add(Rule("Day temperature exhaust", DayPhase.Day, SensorMetric.Temperature, "air_temp_day_c"));
        db.Interlocks.Add(new SafetyInterlock
        {
            Id = Guid.NewGuid(),
            Name = "Relay node offline",
            Enabled = true,
            Priority = 100,
            Kind = InterlockKind.DeviceOffline,
            DeviceId = DemoIds.RelayDevice
        });
        db.Interlocks.Add(new SafetyInterlock
        {
            Id = Guid.NewGuid(),
            Name = "Pump max run",
            Enabled = true,
            Priority = 50,
            Kind = InterlockKind.MaxRunTime,
            TargetActuatorId = DemoIds.Pump,
            MaxRunSeconds = 900
        });
        db.Interlocks.Add(new SafetyInterlock
        {
            Id = Guid.NewGuid(),
            Name = "Reservoir low blocks pump",
            Enabled = true,
            Priority = 80,
            Kind = InterlockKind.MetricThreshold,
            TargetActuatorId = DemoIds.Pump,
            Metric = SensorMetric.ReservoirLevel,
            Operator = ComparisonOperator.LessThan,
            Anchor = ThresholdAnchor.CriticalLow,
            ThresholdParameterKey = "reservoir_level_pct"
        });
        await db.SaveChangesAsync(cancellationToken);
        await EnsureIdentityAsync(db, cancellationToken);
    }

    private static async Task EnsurePhSensorAsync(HydrotronicsDbContext db, CancellationToken cancellationToken)
    {
        if (await db.Sensors.AnyAsync(sensor => sensor.Metric == SensorMetric.Ph, cancellationToken))
        {
            return;
        }

        var device = await db.Devices.FirstOrDefaultAsync(item => item.Id == DemoIds.SensorDevice || item.NodeId == "climate-01", cancellationToken);
        if (device is null)
        {
            return;
        }

        db.Sensors.Add(PhSensor(device.Id));
        await db.SaveChangesAsync(cancellationToken);
    }

    private static Sensor PhSensor(Guid? deviceId = null)
    {
        var sensor = new Sensor
        {
            Id = DemoIds.Ph,
            Name = "Atlas EZO pH",
            Metric = SensorMetric.Ph,
            Unit = "pH",
            Interface = SensorInterface.Uart,
            Driver = "AtlasEzoPh",
            SensorId = "ezo-ph-01",
            Channel = 2,
            Enabled = true,
            Installed = true,
            PhysicalMin = 0,
            PhysicalMax = 14
        };
        if (deviceId is Guid id)
        {
            sensor.DeviceId = id;
        }

        return sensor;
    }

    private static async Task EnsureIdentityAsync(HydrotronicsDbContext db, CancellationToken cancellationToken)
    {
        var devices = await db.Devices.Include(device => device.Sensors).ToListAsync(cancellationToken);
        var ids = devices.Select(device => device.NodeId).Where(id => !string.IsNullOrWhiteSpace(id)).ToList();
        var changed = false;
        foreach (var device in devices.Where(device => string.IsNullOrWhiteSpace(device.NodeId)))
        {
            device.NodeId = NodeIds.Next(ids, device.Role);
            ids.Add(device.NodeId);
            changed = true;
        }

        foreach (var sensor in devices.SelectMany(device => device.Sensors).Where(sensor => string.IsNullOrWhiteSpace(sensor.SensorId)))
        {
            sensor.SensorId = NodeIds.SensorIdFor(sensor.Metric, sensor.Channel);
            sensor.Installed = true;
            changed = true;
        }

        if (changed)
        {
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    private static Actuator Actuator(Guid id, ActuatorKind kind, string name, int relay, int? maxRun) => new()
    {
        Id = id,
        Kind = kind,
        Name = name,
        RelayIndex = relay,
        MaxRunSeconds = maxRun
    };

    private static Schedule Photoperiod(string name, Guid actuatorId) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        ActuatorId = actuatorId,
        Enabled = true,
        Days = Weekday.All,
        StartLocal = new TimeOnly(6, 0),
        EndLocal = new TimeOnly(22, 0),
        DesiredOn = true,
        FollowsPhotoperiod = true
    };

    private static AutomationRule Rule(string name, DayPhase phase, SensorMetric metric, string parameter) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        Enabled = true,
        TargetActuatorId = DemoIds.Exhaust,
        Phase = phase,
        Metric = metric,
        SourceDeviceId = DemoIds.SensorDevice,
        Operator = ComparisonOperator.GreaterThan,
        Anchor = ThresholdAnchor.RangeHigh,
        ThresholdParameterKey = parameter,
        DesiredOn = true
    };
}
