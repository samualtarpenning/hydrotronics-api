using System.Reflection;
using System.Text.Json;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hydrotronics.Infrastructure.Seed;

public static class StageProfileImporter
{
    public const string ResourceName = "Hydrotronics.Infrastructure.Seed.stage-profiles.json";

    public static Stream OpenEmbedded()
    {
        var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName);
        return stream ?? throw new InvalidOperationException($"Embedded stage profile '{ResourceName}' is missing.");
    }

    public static async Task ImportAsync(HydrotronicsDbContext db, Stream json, CancellationToken cancellationToken)
    {
        using var document = await JsonDocument.ParseAsync(json, cancellationToken: cancellationToken);
        var root = document.RootElement;
        var catalog = root.GetProperty("parameters");
        var dynamics = root.TryGetProperty("alarm_dynamics", out var alarmDynamics) ? alarmDynamics : default;

        var order = 0;
        foreach (var stage in root.GetProperty("stages").EnumerateObject())
        {
            AddStage(db, stage.Name, stage.Value, catalog, dynamics, order++, growthStage: true);
        }

        if (root.TryGetProperty("stage_independent", out var independent))
        {
            AddStage(db, "independent", WrapIndependent(independent), catalog, dynamics, 100, growthStage: false);
        }

        var schemaText = "1.0";
        if (root.TryGetProperty("schema_version", out var schema))
        {
            schemaText = schema.ValueKind == JsonValueKind.String ? schema.GetString() ?? "1.0" : schema.GetRawText();
        }

        AddDocument(db, "schema", schemaText);
        CopySection(db, root, "sensor_fault_detection");
        CopySection(db, root, "control_defaults");
        CopySection(db, root, "night_tipburn_program");
        CopySection(db, root, "cultivar_notes");
        await db.SaveChangesAsync(cancellationToken);
    }

    private static JsonElement WrapIndependent(JsonElement parameters)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("name", "Stage-independent");
            writer.WriteString("description", "Thresholds that apply in every growth stage.");
            writer.WritePropertyName("parameters");
            parameters.WriteTo(writer);
            writer.WriteEndObject();
        }

        return JsonDocument.Parse(stream.ToArray()).RootElement.Clone();
    }

    private static void AddStage(
        HydrotronicsDbContext db,
        string key,
        JsonElement stage,
        JsonElement catalog,
        JsonElement dynamics,
        int sortOrder,
        bool growthStage)
    {
        var entity = new GrowStage
        {
            Key = key,
            Name = String(stage, "name") ?? key,
            Description = String(stage, "description") ?? "",
            SortOrder = sortOrder,
            IsGrowthStage = growthStage
        };

        if (stage.TryGetProperty("parameters", out var parameters))
        {
            foreach (var parameter in parameters.EnumerateObject())
            {
                entity.Setpoints.Add(ReadSetpoint(parameter.Name, parameter.Value, catalog, dynamics));
            }
        }

        db.Stages.Add(entity);
    }

    private static ParameterSetpoint ReadSetpoint(string key, JsonElement value, JsonElement catalog, JsonElement dynamics)
    {
        var (rangeLow, rangeHigh) = ReadPair(value, "range");
        var (warnLow, warnHigh) = ReadPair(value, "warning");
        var (critLow, critHigh) = ReadPair(value, "critical");
        double? hysteresis = null;
        int? persistence = null;
        int? criticalPersistence = null;
        if (dynamics.ValueKind == JsonValueKind.Object
            && dynamics.TryGetProperty(key, out var alarm)
            && alarm.ValueKind == JsonValueKind.Object)
        {
            hysteresis = Number(alarm, "hysteresis");
            persistence = Int(alarm, "persistence_s");
            criticalPersistence = Int(alarm, "critical_persistence_s");
        }

        string binding = "";
        string label = key;
        string unit = "";
        if (catalog.ValueKind == JsonValueKind.Object && catalog.TryGetProperty(key, out var meta))
        {
            binding = String(meta, "sensor") ?? "";
            label = String(meta, "label") ?? key;
            unit = String(meta, "unit") ?? "";
        }

        return new ParameterSetpoint
        {
            ParameterKey = key,
            Label = label,
            Unit = unit,
            SensorBinding = binding,
            Target = Number(value, "target"),
            RangeLow = rangeLow,
            RangeHigh = rangeHigh,
            WarnLow = warnLow,
            WarnHigh = warnHigh,
            CritLow = critLow,
            CritHigh = critHigh,
            Hysteresis = hysteresis,
            PersistenceSeconds = persistence,
            CriticalPersistenceSeconds = criticalPersistence,
            Basis = String(value, "basis") ?? "",
            SourcesJson = value.TryGetProperty("sources", out var sources) ? sources.GetRawText() : "[]",
            Notes = String(value, "notes"),
            AlarmWhenWarning = AlarmText(value, "warning"),
            AlarmWhenCritical = AlarmText(value, "critical"),
            LowSideAlarmActiveWhen = String(value, "low_side_alarm_active_when")
        };
    }

    public static async Task RefreshAsync(HydrotronicsDbContext db, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var stream = OpenEmbedded();
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = document.RootElement;
        var catalog = root.GetProperty("parameters");
        var dynamics = root.TryGetProperty("alarm_dynamics", out var alarmDynamics) ? alarmDynamics : default;
        var stages = await db.Stages.Include(stage => stage.Setpoints).ToListAsync(cancellationToken);
        foreach (var stage in root.GetProperty("stages").EnumerateObject())
        {
            UpsertStage(db, stages, stage.Name, stage.Value, catalog, dynamics, growthStage: true);
        }

        if (root.TryGetProperty("stage_independent", out var independent))
        {
            UpsertStage(db, stages, "independent", WrapIndependent(independent), catalog, dynamics, growthStage: false);
        }

        ReplaceDocument(db, "schema", SchemaVersion(root));
        ReplaceSection(db, root, "sensor_fault_detection");
        ReplaceSection(db, root, "control_defaults");
        ReplaceSection(db, root, "night_tipburn_program");
        ReplaceSection(db, root, "cultivar_notes");
        var settings = await db.Settings.FirstOrDefaultAsync(cancellationToken);
        if (settings is not null)
        {
            settings.ProfileSchemaVersion = ProfileRevision(root);
            settings.ProfilesImportedAt = now;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public static string ProfileRevision(JsonElement root)
    {
        var generated = root.TryGetProperty("generated", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        return string.IsNullOrWhiteSpace(generated) ? SchemaVersion(root) : SchemaVersion(root) + "+" + generated;
    }

    private static void UpsertStage(
        HydrotronicsDbContext db,
        List<GrowStage> stages,
        string key,
        JsonElement stage,
        JsonElement catalog,
        JsonElement dynamics,
        bool growthStage)
    {
        var entity = stages.FirstOrDefault(item => item.Key == key);
        if (entity is null)
        {
            AddStage(db, key, stage, catalog, dynamics, stages.Count, growthStage);
            return;
        }

        entity.Name = String(stage, "name") ?? entity.Name;
        entity.Description = String(stage, "description") ?? entity.Description;
        entity.IsGrowthStage = growthStage;
        if (!stage.TryGetProperty("parameters", out var parameters))
        {
            return;
        }

        foreach (var parameter in parameters.EnumerateObject())
        {
            var template = ReadSetpoint(parameter.Name, parameter.Value, catalog, dynamics);
            var current = entity.Setpoints.FirstOrDefault(item => item.ParameterKey == parameter.Name);
            if (current is null)
            {
                entity.Setpoints.Add(template);
                continue;
            }

            current.Label = template.Label;
            current.Unit = template.Unit;
            current.SensorBinding = template.SensorBinding;
            current.Basis = template.Basis;
            current.SourcesJson = template.SourcesJson;
            current.Notes = template.Notes;
            current.AlarmWhenWarning = template.AlarmWhenWarning;
            current.AlarmWhenCritical = template.AlarmWhenCritical;
            current.LowSideAlarmActiveWhen = template.LowSideAlarmActiveWhen;
            if (current.IsCustomized)
            {
                continue;
            }

            current.Target = template.Target;
            current.RangeLow = template.RangeLow;
            current.RangeHigh = template.RangeHigh;
            current.WarnLow = template.WarnLow;
            current.WarnHigh = template.WarnHigh;
            current.CritLow = template.CritLow;
            current.CritHigh = template.CritHigh;
            current.Hysteresis = template.Hysteresis;
            current.PersistenceSeconds = template.PersistenceSeconds;
            current.CriticalPersistenceSeconds = template.CriticalPersistenceSeconds;
        }
    }

    private static string SchemaVersion(JsonElement root)
    {
        if (!root.TryGetProperty("schema_version", out var schema))
        {
            return "1.0";
        }

        return schema.ValueKind == JsonValueKind.String ? schema.GetString() ?? "1.0" : schema.GetRawText();
    }

    private static void ReplaceSection(HydrotronicsDbContext db, JsonElement root, string name)
    {
        if (root.TryGetProperty(name, out var element))
        {
            ReplaceDocument(db, name, element.GetRawText());
        }
    }

    private static void ReplaceDocument(HydrotronicsDbContext db, string key, string json)
    {
        var existing = db.Documents.Local.FirstOrDefault(item => item.Key == key) ?? db.Documents.FirstOrDefault(item => item.Key == key);
        if (existing is null)
        {
            db.Documents.Add(new SystemDocument { Key = key, Json = json });
            return;
        }

        existing.Json = json;
    }

    private static string? AlarmText(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty("alarm_when", out var alarm) || alarm.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return String(alarm, name);
    }

    private static (double? Low, double? High) ReadPair(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var element))
        {
            return (null, null);
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            var items = element.EnumerateArray().ToList();
            return (items.Count > 0 ? JsonNumber(items[0]) : null, items.Count > 1 ? JsonNumber(items[1]) : null);
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            return (Number(element, "low"), Number(element, "high"));
        }

        return (null, null);
    }

    private static void CopySection(HydrotronicsDbContext db, JsonElement root, string name)
    {
        if (root.TryGetProperty(name, out var element))
        {
            AddDocument(db, name, element.GetRawText());
        }
    }

    private static void AddDocument(HydrotronicsDbContext db, string key, string json)
        => db.Documents.Add(new SystemDocument { Key = key, Json = json });

    private static string? String(JsonElement parent, string name)
        => parent.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String ? element.GetString() : null;

    private static double? Number(JsonElement parent, string name)
        => parent.TryGetProperty(name, out var element) ? JsonNumber(element) : null;

    private static int? Int(JsonElement parent, string name)
        => parent.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.Number ? element.GetInt32() : null;

    private static double? JsonNumber(JsonElement element)
        => element.ValueKind == JsonValueKind.Number ? element.GetDouble() : null;
}

public static class SensorFaultPolicyLoader
{
    public static async Task<Hydrotronics.Application.Alerts.SensorFaultPolicy> LoadAsync(HydrotronicsDbContext db, CancellationToken cancellationToken)
    {
        var row = await db.Documents.AsNoTracking().FirstOrDefaultAsync(x => x.Key == "sensor_fault_detection", cancellationToken);
        if (row is null)
        {
            return new Hydrotronics.Application.Alerts.SensorFaultPolicy();
        }

        using var document = JsonDocument.Parse(row.Json);
        return Hydrotronics.Application.Alerts.SensorFaultPolicyParser.Parse(document.RootElement);
    }
}
