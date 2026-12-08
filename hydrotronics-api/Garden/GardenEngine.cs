using HydrotronicsApi.Data;
using HydrotronicsApi.Models;

namespace HydrotronicsApi.Garden;

/// <summary>
/// Current tower, reservoir, and command state. Readings and commands are stored in SQLite.
/// Until a board reports, moisture drifts the same way the kiosk mock does.
/// </summary>
public sealed class GardenEngine : IDisposable
{
    private readonly object _gate = new();
    private readonly GardenDatabase _db;
    private readonly TimeSpan _offlineAfter;
    private readonly TimeSpan _persistEvery;
    private readonly double _capacityDefault;
    private readonly List<MutableLevel> _levels = [];
    private readonly Dictionary<string, NodeContactState> _nodes = new()
    {
        ["tower"] = new NodeContactState(),
        ["reservoir"] = new NodeContactState(),
        ["lights"] = new NodeContactState(),
    };

    private double _reservoir = 64;
    private double _capacity = 18;
    private string? _pumpLevelId;
    private DateTimeOffset _lastReadingPersist;
    private bool _disposed;

    public GardenEngine(GardenOptions options, string databasePath)
    {
        ArgumentNullException.ThrowIfNull(options);
        DatabasePath = databasePath;
        _offlineAfter = TimeSpan.FromSeconds(Math.Max(1, options.NodeOfflineAfterSeconds));
        _persistEvery = TimeSpan.FromSeconds(options.PersistIntervalSeconds < 1 ? 15 : options.PersistIntervalSeconds);
        _capacityDefault = options.CapacityLiters > 0 ? options.CapacityLiters : 18;
        _db = new GardenDatabase(databasePath);
        LoadOrSeed(DateTimeOffset.UtcNow);
    }

    public string DatabasePath { get; }

    public event Action<string?>? PumpChanged;

    public event Action<string, bool>? LightChanged;

    public GardenSnapshot Snapshot()
    {
        lock (_gate)
            return Build(DateTimeOffset.UtcNow);
    }

    public GardenSnapshot? Water(string levelId)
    {
        var id = PlantingLevels.Canonical(levelId);
        if (id is null)
            return null;

        GardenSnapshot snapshot;
        lock (_gate)
        {
            var level = Find(id);
            if (level is null)
                return null;

            _pumpLevelId = id;
            level.LastWatered = DateTimeOffset.UtcNow;
            _db.InTransaction(() =>
            {
                _db.UpsertLevel(ToRow(level));
                _db.SaveReservoir(_reservoir, _capacity, _pumpLevelId);
            });
            snapshot = Build(DateTimeOffset.UtcNow);
        }

        PumpChanged?.Invoke(id);
        return snapshot;
    }

    public GardenSnapshot StopPump()
    {
        GardenSnapshot snapshot;
        lock (_gate)
        {
            _pumpLevelId = null;
            _db.SaveReservoir(_reservoir, _capacity, null);
            snapshot = Build(DateTimeOffset.UtcNow);
        }

        PumpChanged?.Invoke(null);
        return snapshot;
    }

    public GardenSnapshot? SetLight(string levelId, bool on)
    {
        var id = PlantingLevels.Canonical(levelId);
        if (id is null)
            return null;

        GardenSnapshot snapshot;
        lock (_gate)
        {
            var level = Find(id);
            if (level is null)
                return null;

            level.LightOn = on;
            _db.UpsertLevel(ToRow(level));
            snapshot = Build(DateTimeOffset.UtcNow);
        }

        LightChanged?.Invoke(id, on);
        return snapshot;
    }

    public void ApplyTowerMoisture(IReadOnlyDictionary<string, double> moisture, DateTimeOffset observedAt)
    {
        var pumpChanged = false;
        lock (_gate)
        {
            if (_disposed)
                return;

            NoteSeen("tower", observedAt);
            foreach (var pair in moisture)
            {
                var id = PlantingLevels.Canonical(pair.Key);
                var level = id is null ? null : Find(id);
                if (level is null || id is null)
                    continue;

                level.Moisture = Math.Clamp(pair.Value, 0, 100);
                _db.UpsertLevel(ToRow(level));
                _db.InsertReading(observedAt, id, level.Moisture);
                if (_pumpLevelId == id && level.Moisture >= 96)
                {
                    _pumpLevelId = null;
                    pumpChanged = true;
                }
            }

            if (pumpChanged)
                _db.SaveReservoir(_reservoir, _capacity, null);
        }

        if (pumpChanged)
            PumpChanged?.Invoke(null);
    }

    public void ApplyReservoirLevel(double levelPercent, DateTimeOffset observedAt)
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            NoteSeen("reservoir", observedAt);
            _reservoir = Math.Clamp(levelPercent, 0, 100);
            _db.SaveReservoir(_reservoir, _capacity, _pumpLevelId);
            _db.InsertReading(observedAt, "reservoir", _reservoir);
        }
    }

    public void ApplyLights(IReadOnlyDictionary<string, bool> lights, DateTimeOffset observedAt)
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            NoteSeen("lights", observedAt);
            foreach (var pair in lights)
            {
                var id = PlantingLevels.Canonical(pair.Key);
                var level = id is null ? null : Find(id);
                if (level is null)
                    continue;

                level.LightOn = pair.Value;
                _db.UpsertLevel(ToRow(level));
            }
        }
    }

    public void NoteNode(string nodeId, DateTimeOffset observedAt)
    {
        if (nodeId is not ("tower" or "reservoir" or "lights"))
            return;

        lock (_gate)
        {
            if (_disposed)
                return;

            NoteSeen(nodeId, observedAt);
        }
    }

    public void TickSimulation(DateTimeOffset now)
    {
        var pumpChanged = false;
        lock (_gate)
        {
            if (_disposed)
                return;

            var pumpBefore = _pumpLevelId;
            if (!_nodes["tower"].EverSeen)
            {
                foreach (var level in _levels)
                {
                    var watering = _pumpLevelId == level.Id;
                    var delta = watering ? 0.7 : -0.045;
                    delta += (Random.Shared.NextDouble() - 0.48) * 0.03;
                    level.Moisture = Math.Clamp(level.Moisture + delta, 0, 100);
                    if (watering && level.Moisture >= 96)
                        _pumpLevelId = null;
                }
            }

            if (!_nodes["reservoir"].EverSeen)
            {
                _reservoir = _pumpLevelId is null
                    ? Math.Clamp(_reservoir + (Random.Shared.NextDouble() - 0.5) * 0.02, 0, 100)
                    : Math.Clamp(_reservoir - 0.05, 8, 100);
            }

            if (_pumpLevelId != pumpBefore)
            {
                pumpChanged = true;
                _db.SaveReservoir(_reservoir, _capacity, _pumpLevelId);
            }

            if (now - _lastReadingPersist >= _persistEvery)
                PersistLocked(now);
        }

        if (pumpChanged)
            PumpChanged?.Invoke(_pumpLevelId);
    }

    public void PersistReadings(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            PersistLocked(now);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _disposed = true;
            PersistLocked(DateTimeOffset.UtcNow);
            _db.Dispose();
        }
    }

    private void LoadOrSeed(DateTimeOffset now)
    {
        var rows = _db.LoadLevels().ToDictionary(row => row.Id, StringComparer.OrdinalIgnoreCase);
        var reservoir = _db.LoadReservoir();
        var complete = reservoir is not null && PlantingLevels.All.All(level => rows.ContainsKey(level.Id));
        if (!complete)
        {
            Seed(now);
            return;
        }

        foreach (var level in PlantingLevels.All)
        {
            var row = rows[level.Id];
            _levels.Add(new MutableLevel(row.Id, row.Name, row.Tier, row.Moisture, row.LastWatered, row.LightOn));
        }

        _reservoir = reservoir!.LevelPercent;
        _capacity = reservoir.CapacityLiters;
        _pumpLevelId = PlantingLevels.Canonical(reservoir.PumpLevelId);
        foreach (var contact in _db.LoadNodes())
        {
            if (!_nodes.TryGetValue(contact.Id, out var state))
                continue;

            state.EverSeen = contact.EverSeen;
            state.LastSeen = contact.LastSeen;
        }

        _lastReadingPersist = now;
    }

    private void Seed(DateTimeOffset now)
    {
        var seeded = new (string Id, string Name, int Tier, double Moisture, int HoursAgo, bool Light)[]
        {
            ("crown", "Crown", 4, 78, 2, false),
            ("upper", "Upper", 3, 63, 3, false),
            ("mid", "Mid", 2, 48, 5, true),
            ("base", "Base", 1, 27, 6, false),
        };

        _levels.Clear();
        _reservoir = 64;
        _capacity = _capacityDefault;
        _pumpLevelId = null;

        _db.InTransaction(() =>
        {
            foreach (var item in seeded)
            {
                var level = new MutableLevel(
                    item.Id,
                    item.Name,
                    item.Tier,
                    item.Moisture,
                    now.AddHours(-item.HoursAgo),
                    item.Light);
                _levels.Add(level);
                _db.UpsertLevel(ToRow(level));
                _db.InsertReading(now, item.Id, item.Moisture);
            }

            _db.SaveReservoir(_reservoir, _capacity, null);
            _db.InsertReading(now, "reservoir", _reservoir);
        });

        _lastReadingPersist = now;
    }

    private void PersistLocked(DateTimeOffset now)
    {
        _db.InTransaction(() =>
        {
            foreach (var level in _levels)
            {
                _db.UpsertLevel(ToRow(level));
                _db.InsertReading(now, level.Id, level.Moisture);
            }

            _db.SaveReservoir(_reservoir, _capacity, _pumpLevelId);
            _db.InsertReading(now, "reservoir", _reservoir);
            _db.PruneReadings(now.AddDays(-14));
        });
        _lastReadingPersist = now;
    }

    private void NoteSeen(string nodeId, DateTimeOffset when)
    {
        var state = _nodes[nodeId];
        state.EverSeen = true;
        state.LastSeen = when;
        _db.SaveNode(nodeId, when, everSeen: true);
    }

    private GardenSnapshot Build(DateTimeOffset now)
    {
        var levels = new List<PlantingLevel>(_levels.Count);
        foreach (var level in _levels)
        {
            levels.Add(new PlantingLevel(
                level.Id,
                level.Name,
                level.Tier,
                level.Moisture,
                level.LastWatered,
                level.LightOn,
                _pumpLevelId == level.Id));
        }

        var feeding = levels.FirstOrDefault(level => level.Watering);
        var reservoir = new ReservoirState(_reservoir, _capacity, feeding is not null, feeding?.Name);
        var nodes = new EspNode[]
        {
            BuildNode("tower", "Tower sensors", now),
            BuildNode("reservoir", "Reservoir and pump", now),
            BuildNode("lights", "Lights", now),
        };

        return new GardenSnapshot(now, levels, nodes, reservoir);
    }

    private EspNode BuildNode(string id, string name, DateTimeOffset now)
    {
        var state = _nodes[id];
        if (!state.EverSeen)
            return new EspNode(id, name, true, LiveStatus(id));

        var fresh = state.LastSeen is DateTimeOffset seen && now - seen <= _offlineAfter;
        return new EspNode(id, name, fresh, fresh ? LiveStatus(id) : SilentStatus(state, now));
    }

    private string LiveStatus(string id)
    {
        switch (id)
        {
            case "tower":
                return "4 probes reporting";
            case "reservoir":
                var feeding = _pumpLevelId is null ? null : Find(_pumpLevelId);
                return feeding is null ? "Pump is off" : $"Pump feeding {feeding.Name}";
            default:
                var lightsOn = 0;
                foreach (var level in _levels)
                {
                    if (level.LightOn)
                        lightsOn++;
                }

                return lightsOn == 0 ? "All lights off" : $"{lightsOn} of 4 lights on";
        }
    }

    private static string SilentStatus(NodeContactState state, DateTimeOffset now)
    {
        if (state.LastSeen is not DateTimeOffset seen)
            return "No report";

        var elapsed = now - seen;
        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;

        if (elapsed.TotalSeconds < 90)
            return $"No report for {(int)elapsed.TotalSeconds}s";

        return $"No report for {Math.Max(1, (int)elapsed.TotalMinutes)}m";
    }

    private MutableLevel? Find(string levelId)
    {
        foreach (var level in _levels)
        {
            if (level.Id == levelId)
                return level;
        }

        return null;
    }

    private static LevelRow ToRow(MutableLevel level) =>
        new(level.Id, level.Name, level.Tier, level.Moisture, level.LastWatered, level.LightOn);

    private sealed class MutableLevel(
        string id,
        string name,
        int tier,
        double moisture,
        DateTimeOffset lastWatered,
        bool lightOn)
    {
        public string Id { get; } = id;
        public string Name { get; } = name;
        public int Tier { get; } = tier;
        public double Moisture { get; set; } = moisture;
        public DateTimeOffset LastWatered { get; set; } = lastWatered;
        public bool LightOn { get; set; } = lightOn;
    }

    private sealed class NodeContactState
    {
        public DateTimeOffset? LastSeen { get; set; }
        public bool EverSeen { get; set; }
    }
}
