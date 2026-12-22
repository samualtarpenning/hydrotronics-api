namespace Hydrotronics.TimersService.Options;

public sealed class TimersServiceOptions
{
    public const string Section = "TimersService";
    public const string DefaultDatabasePath = "/var/lib/hydrotronics/hydrotronics-timers.db";
    public const string DefaultListenUrl = "http://127.0.0.1:8081";

    /// <summary>
    /// When set on Hydrotronics.Api, v2 timer and settings routes are forwarded to this base URL.
    /// Empty keeps those routes in-process so local development and tests can run as one process.
    /// </summary>
    public string BaseUrl { get; set; } = "";

    public string DatabasePath { get; set; } = DefaultDatabasePath;

    public int EvaluationIntervalSeconds { get; set; } = 5;

    public int ProxyTimeoutSeconds { get; set; } = 10;
}

public sealed class TimersAuthOptions
{
    public const string Section = "Auth";
    public string ApiKey { get; set; } = "";
}
