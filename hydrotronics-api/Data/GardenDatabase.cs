using System.Globalization;
using Microsoft.Data.Sqlite;

namespace HydrotronicsApi.Data;

public sealed record LevelRow(
    string Id,
    string Name,
    int Tier,
    double Moisture,
    DateTimeOffset LastWatered,
    bool LightOn);

public sealed record ReservoirRow(double LevelPercent, double CapacityLiters, string? PumpLevelId);

public sealed record NodeContactRow(string Id, DateTimeOffset? LastSeen, bool EverSeen);

/// <summary>
/// SQLite file for current pocket and pump state, plus a readings history.
/// One connection, used only from <c>GardenEngine</c>'s lock.
/// </summary>
public sealed class GardenDatabase : IDisposable
{
    private readonly SqliteConnection _connection;
    private SqliteTransaction? _transaction;

    public GardenDatabase(string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        _connection = new SqliteConnection($"Data Source={path};Pooling=False");
        _connection.Open();
        Execute("PRAGMA journal_mode=WAL;");
        Execute("PRAGMA busy_timeout=5000;");
        Execute(
            """
            CREATE TABLE IF NOT EXISTS level_state (
              id TEXT PRIMARY KEY,
              name TEXT NOT NULL,
              tier INTEGER NOT NULL,
              moisture REAL NOT NULL,
              last_watered TEXT NOT NULL,
              light_on INTEGER NOT NULL
            );

            CREATE TABLE IF NOT EXISTS reservoir_state (
              id INTEGER PRIMARY KEY CHECK (id = 1),
              level_percent REAL NOT NULL,
              capacity_liters REAL NOT NULL,
              pump_level_id TEXT NULL
            );

            CREATE TABLE IF NOT EXISTS readings (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              observed_at TEXT NOT NULL,
              source TEXT NOT NULL,
              value REAL NOT NULL
            );

            CREATE INDEX IF NOT EXISTS ix_readings_source_time ON readings (source, observed_at);

            CREATE TABLE IF NOT EXISTS node_contact (
              id TEXT PRIMARY KEY,
              last_seen TEXT NULL,
              ever_seen INTEGER NOT NULL
            );
            """);
    }

    public void Dispose() => _connection.Dispose();

    public void InTransaction(Action work)
    {
        using var tx = _connection.BeginTransaction();
        _transaction = tx;
        try
        {
            work();
            tx.Commit();
        }
        finally
        {
            _transaction = null;
        }
    }

    public List<LevelRow> LoadLevels()
    {
        using var cmd = Command(
            """
            SELECT id, name, tier, moisture, last_watered, light_on
            FROM level_state
            """);
        using var reader = cmd.ExecuteReader();
        var rows = new List<LevelRow>();
        while (reader.Read())
        {
            rows.Add(new LevelRow(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetInt32(2),
                reader.GetDouble(3),
                ParseTime(reader.GetString(4)),
                reader.GetInt64(5) != 0));
        }

        return rows;
    }

    public ReservoirRow? LoadReservoir()
    {
        using var cmd = Command(
            """
            SELECT level_percent, capacity_liters, pump_level_id
            FROM reservoir_state
            WHERE id = 1
            """);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return null;

        var pump = reader.IsDBNull(2) ? null : reader.GetString(2);
        return new ReservoirRow(reader.GetDouble(0), reader.GetDouble(1), pump);
    }

    public List<NodeContactRow> LoadNodes()
    {
        using var cmd = Command("SELECT id, last_seen, ever_seen FROM node_contact");
        using var reader = cmd.ExecuteReader();
        var rows = new List<NodeContactRow>();
        while (reader.Read())
        {
            DateTimeOffset? seen = reader.IsDBNull(1) ? null : ParseTime(reader.GetString(1));
            rows.Add(new NodeContactRow(reader.GetString(0), seen, reader.GetInt64(2) != 0));
        }

        return rows;
    }

    public void UpsertLevel(LevelRow level) =>
        Execute(
            """
            INSERT INTO level_state (id, name, tier, moisture, last_watered, light_on)
            VALUES (@id, @name, @tier, @moisture, @watered, @light)
            ON CONFLICT(id) DO UPDATE SET
              name = excluded.name,
              tier = excluded.tier,
              moisture = excluded.moisture,
              last_watered = excluded.last_watered,
              light_on = excluded.light_on;
            """,
            ("@id", level.Id),
            ("@name", level.Name),
            ("@tier", level.Tier),
            ("@moisture", level.Moisture),
            ("@watered", Format(level.LastWatered)),
            ("@light", level.LightOn ? 1 : 0));

    public void SaveReservoir(double levelPercent, double capacityLiters, string? pumpLevelId) =>
        Execute(
            """
            INSERT INTO reservoir_state (id, level_percent, capacity_liters, pump_level_id)
            VALUES (1, @percent, @capacity, @pump)
            ON CONFLICT(id) DO UPDATE SET
              level_percent = excluded.level_percent,
              capacity_liters = excluded.capacity_liters,
              pump_level_id = excluded.pump_level_id;
            """,
            ("@percent", levelPercent),
            ("@capacity", capacityLiters),
            ("@pump", pumpLevelId));

    public void InsertReading(DateTimeOffset observedAt, string source, double value) =>
        Execute(
            """
            INSERT INTO readings (observed_at, source, value)
            VALUES (@at, @source, @value);
            """,
            ("@at", Format(observedAt)),
            ("@source", source),
            ("@value", value));

    public void PruneReadings(DateTimeOffset olderThan) =>
        Execute(
            "DELETE FROM readings WHERE observed_at < @cut;",
            ("@cut", Format(olderThan)));

    public void SaveNode(string id, DateTimeOffset? lastSeen, bool everSeen) =>
        Execute(
            """
            INSERT INTO node_contact (id, last_seen, ever_seen)
            VALUES (@id, @seen, @ever)
            ON CONFLICT(id) DO UPDATE SET
              last_seen = excluded.last_seen,
              ever_seen = excluded.ever_seen;
            """,
            ("@id", id),
            ("@seen", lastSeen is null ? null : Format(lastSeen.Value)),
            ("@ever", everSeen ? 1 : 0));

    private SqliteCommand Command(string sql)
    {
        var cmd = _connection.CreateCommand();
        cmd.Transaction = _transaction;
        cmd.CommandText = sql;
        return cmd;
    }

    private void Execute(string sql, params (string Name, object? Value)[] parameters)
    {
        using var cmd = Command(sql);
        foreach (var (name, value) in parameters)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    private static string Format(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTime(string text) =>
        DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
