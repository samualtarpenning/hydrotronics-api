namespace HydrotronicsApi.Garden;

public static class PlantingLevels
{
    public static readonly IReadOnlyList<(string Id, string Name, int Tier)> All =
    [
        ("crown", "Crown", 4),
        ("upper", "Upper", 3),
        ("mid", "Mid", 2),
        ("base", "Base", 1),
    ];

    public static string? Canonical(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;

        foreach (var level in All)
        {
            if (level.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                return level.Id;
        }

        return null;
    }
}
