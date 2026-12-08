namespace HydrotronicsApi.Models;

/// <summary>
/// Same records the kiosk uses in GardenModels.cs. Property names are the HTTP contract.
/// </summary>
public sealed record PlantingLevel(
    string Id,
    string Name,
    int Tier,
    double Moisture,
    DateTimeOffset LastWatered,
    bool LightOn,
    bool Watering);

public sealed record EspNode(string Id, string Name, bool Online, string Status);

public sealed record ReservoirState(
    double LevelPercent,
    double CapacityLiters,
    bool PumpOn,
    string? PumpTargetName);

public sealed record GardenSnapshot(
    DateTimeOffset ObservedAt,
    IReadOnlyList<PlantingLevel> Levels,
    IReadOnlyList<EspNode> Nodes,
    ReservoirState Reservoir);
