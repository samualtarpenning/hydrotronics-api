using System.Text.RegularExpressions;

namespace Hydrotronics.Application.Updates;

public static partial class UpdateTargets
{
    public const string ServerApi = "server-api";
    public const string TimersService = "timers-service";
    public const string Kiosk = "kiosk";
    public const string Camera = "camera";
    public const string Desktop = "desktop";
    public const string RelayEspPrefix = "relay-esp:";
    public const string SensorEspPrefix = "sensor-esp:";

    public static readonly string[] FixedIds = [ServerApi, TimersService, Kiosk, Camera, Desktop];

    public static int InstallRank(string target)
    {
        if (IsRelayEsp(target) || IsSensorEsp(target))
        {
            return 1;
        }

        return target switch
        {
            Camera => 2,
            Kiosk => 3,
            TimersService => 4,
            ServerApi => 5,
            Desktop => 6,
            _ => 99
        };
    }

    public static bool IsEsp(string target) => IsRelayEsp(target) || IsSensorEsp(target);

    public static bool IsRelayEsp(string target) => target.StartsWith(RelayEspPrefix, StringComparison.Ordinal);

    public static bool IsSensorEsp(string target) => target.StartsWith(SensorEspPrefix, StringComparison.Ordinal);

    public static bool IsRelayAffecting(string target)
        => IsEsp(target) || target is ServerApi or TimersService;

    public static bool IsKnownShape(string target)
    {
        if (FixedIds.Contains(target, StringComparer.Ordinal))
        {
            return true;
        }

        return TryDeviceId(target, out _);
    }

    public static bool TryDeviceId(string target, out Guid deviceId)
    {
        deviceId = default;
        string? rest = null;
        if (IsRelayEsp(target))
        {
            rest = target[RelayEspPrefix.Length..];
        }
        else if (IsSensorEsp(target))
        {
            rest = target[SensorEspPrefix.Length..];
        }

        return rest is not null && Guid.TryParse(rest, out deviceId);
    }

    public static string RelayEsp(Guid deviceId) => RelayEspPrefix + deviceId.ToString("D");

    public static string SensorEsp(Guid deviceId) => SensorEspPrefix + deviceId.ToString("D");

    public static bool IsValidJobId(string? jobId) => jobId is not null && JobIdRegex().IsMatch(jobId);

    public static IReadOnlyList<string> SortForInstall(IEnumerable<string> targets)
        => targets.Distinct(StringComparer.Ordinal)
            .OrderBy(InstallRank)
            .ThenBy(item => item, StringComparer.Ordinal)
            .ToList();

    [GeneratedRegex(@"^upd-[0-9]{8}-[0-9]{6}-[0-9a-f]{4}$", RegexOptions.CultureInvariant)]
    private static partial Regex JobIdRegex();
}
