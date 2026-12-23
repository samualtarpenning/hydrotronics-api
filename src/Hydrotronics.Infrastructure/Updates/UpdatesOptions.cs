namespace Hydrotronics.Infrastructure.Updates;

public sealed class UpdatesOptions
{
    public const string Section = "Updates";

    public string RootPath { get; set; } = "/var/lib/hydrotronics/updates";
    public string HelperMode { get; set; } = "systemd";
    public string HelperUnitPrefix { get; set; } = "hydrotronics-updater@";
    public string ServerUpdateScript { get; set; } = "/usr/local/bin/hydrotronics-update";
    public string TimersUpdateScript { get; set; } = "/usr/local/bin/hydrotronics-timers-update";
    public string ServerAppDir { get; set; } = "/opt/hydrotronics";
    public string TimersAppDir { get; set; } = "/opt/hydrotronics-timers";
    public string TimersHealthUrl { get; set; } = "http://127.0.0.1:8081/health";
    public string ServerHealthUrl { get; set; } = "http://127.0.0.1:8080/health";
    public string KioskHost { get; set; } = "10.42.0.10";
    public string KioskUser { get; set; } = "samual";
    public string KioskSshKeyPath { get; set; } = "/var/lib/hydrotronics/.ssh/kiosk_ed25519";
    public string KioskKnownHostsPath { get; set; } = "/var/lib/hydrotronics/.ssh/known_hosts";
    public string CameraHealthUrl { get; set; } = "http://10.42.0.20:8090/health";
    public string GitHubApiBase { get; set; } = "https://api.github.com";
    public string ApiRepo { get; set; } = "samualtarpenning/hydrotronics-api";
    public string KioskRepo { get; set; } = "samualtarpenning/hydrotronics-kiosk";
    public int CheckTimeoutSeconds { get; set; } = 25;
    public int HelperTimeoutMinutes { get; set; } = 10;
    public int HelperWatchTimeoutSeconds { get; set; } = 90;
    public int HelperWatchPollMilliseconds { get; set; } = 500;
    public bool ProbeLan { get; set; } = true;
    public bool AllowGitHub { get; set; } = true;
}

public interface IGitHubReleaseClient
{
    Task<GitHubRelease?> GetLatestAsync(string repo, CancellationToken cancellationToken);
    Task<GitHubRelease?> GetByTagAsync(string repo, string tag, CancellationToken cancellationToken);
    Task DownloadAsync(string url, string destination, IProgress<int>? percent, CancellationToken cancellationToken);
    Task<string> GetStringAsync(string url, CancellationToken cancellationToken);
    Task<bool> CanReachAsync(CancellationToken cancellationToken);
}

public sealed class GitHubRelease
{
    public string Tag { get; set; } = "";
    public string? Name { get; set; }
    public string? Body { get; set; }
    public string? HtmlUrl { get; set; }
    public DateTimeOffset? PublishedUtc { get; set; }
    public List<GitHubAsset> Assets { get; set; } = [];
}

public sealed class GitHubAsset
{
    public string Name { get; set; } = "";
    public long Size { get; set; }
    public string DownloadUrl { get; set; } = "";
}

public interface IKioskClient
{
    Task<KioskStatus> ProbeAsync(CancellationToken cancellationToken);
    Task PushAndInstallAsync(string localFile, string sha256, IProgress<int>? percent, CancellationToken cancellationToken);
}

public sealed class KioskStatus
{
    public bool Online { get; set; }
    public string? InstalledSha256 { get; set; }
    public string? ReleaseVersion { get; set; }
    public string? Commit { get; set; }
}

public interface IUpdateHelper
{
    Task<bool> IsAvailableAsync(CancellationToken cancellationToken);
    Task StartServerUpdateAsync(string jobId, CancellationToken cancellationToken);
    Task InstallTimersAsync(string tag, bool force, CancellationToken cancellationToken);
}

public interface ILanProbe
{
    Task<bool> HttpOkAsync(string url, CancellationToken cancellationToken);
}
