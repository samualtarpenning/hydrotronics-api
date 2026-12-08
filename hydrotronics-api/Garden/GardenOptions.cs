namespace HydrotronicsApi.Garden;

public sealed class GardenOptions
{
    public const string Section = "Garden";

    public string DatabasePath { get; set; } = "data/hydrotronics-garden.db";

    /// <summary>
    /// Drift moisture and the reservoir until an ESP8266 has reported.
    /// </summary>
    public bool Simulate { get; set; } = true;

    public double SimulationIntervalSeconds { get; set; } = 1;

    public double PersistIntervalSeconds { get; set; } = 15;

    public double CapacityLiters { get; set; } = 18;

    /// <summary>
    /// After a board has been seen, it is Down when it stays quiet this long.
    /// </summary>
    public int NodeOfflineAfterSeconds { get; set; } = 30;
}

public static class GardenPaths
{
    public static string Resolve(string contentRoot, string configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
            configured = "data/hydrotronics-garden.db";

        if (Path.IsPathRooted(configured))
            return configured;

        return Path.GetFullPath(Path.Combine(contentRoot, configured));
    }
}
