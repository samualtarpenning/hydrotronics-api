using System.Globalization;
using System.Text.RegularExpressions;

namespace Hydrotronics.Application.Updates;

public static partial class UpdateVersions
{
    public static string? NormalizeSemver(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
        {
            text = text[1..];
        }

        return Semver().IsMatch(text) ? "v" + text : value.Trim();
    }

    public static bool SemverNewer(string? available, string? current)
    {
        if (!TrySemver(available, out var next) || !TrySemver(current, out var installed))
        {
            return !string.IsNullOrWhiteSpace(available)
                && !string.Equals(available, current, StringComparison.OrdinalIgnoreCase);
        }

        return next.CompareTo(installed) > 0;
    }

    public static bool SameSemver(string? left, string? right)
    {
        if (TrySemver(left, out var a) && TrySemver(right, out var b))
        {
            return a.CompareTo(b) == 0;
        }

        return string.Equals(left?.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static string ShortCommit(string? commit)
    {
        if (string.IsNullOrWhiteSpace(commit))
        {
            return "";
        }

        var value = commit.Trim();
        return value.Length <= 7 ? value : value[..7];
    }

    public static bool IsSemver(string? value) => TrySemver(value, out _);

    public static bool IsSha256(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var text = value.Trim();
        return text.Length == 64 && Sha256Hex().IsMatch(text);
    }

    public static string? DisplayKioskVersion(string? releaseVersion, string? sha256)
    {
        if (IsSemver(releaseVersion))
        {
            return NormalizeSemver(releaseVersion);
        }

        var version = releaseVersion?.Trim();
        if (!string.IsNullOrWhiteSpace(version) && !IsSha256(version))
        {
            return version.Length <= 7 ? version : ShortCommit(version);
        }

        var hash = IsSha256(sha256) ? sha256!.Trim() : IsSha256(version) ? version : null;
        return hash is null ? null : ShortCommit(hash);
    }

    public static string? ResolveKioskAvailableVersion(string? tag, string? releaseInfoVersion, string? releaseInfoCommit = null)
    {
        if (IsSemver(releaseInfoVersion))
        {
            return NormalizeSemver(releaseInfoVersion);
        }

        if (IsSemver(tag))
        {
            return NormalizeSemver(tag);
        }

        if (IsSha256(releaseInfoVersion))
        {
            return ShortCommit(releaseInfoVersion);
        }

        if (IsSha256(tag))
        {
            return ShortCommit(tag);
        }

        if (!string.IsNullOrWhiteSpace(releaseInfoCommit))
        {
            return ShortCommit(releaseInfoCommit);
        }

        if (string.IsNullOrWhiteSpace(tag))
        {
            return null;
        }

        var trimmed = tag.Trim();
        return trimmed.Length == 64 ? ShortCommit(trimmed) : trimmed;
    }

    public static bool KioskIsUpToDate(string? installedSha256, string? availableSha256, string? currentVersion, string? availableVersion)
    {
        if (IsSha256(installedSha256) && IsSha256(availableSha256)
            && string.Equals(installedSha256!.Trim(), availableSha256!.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IsSemver(currentVersion) && IsSemver(availableVersion) && !SemverNewer(availableVersion, currentVersion);
    }

    public static bool FirmwareHasOta(string? firmware)
    {
        if (string.IsNullOrWhiteSpace(firmware))
        {
            return false;
        }

        var match = Firmware().Match(firmware.Trim());
        if (!match.Success)
        {
            return false;
        }

        var major = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        var minor = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
        return major > 0 || minor >= 3;
    }

    private static bool TrySemver(string? value, out Version version)
    {
        version = new Version(0, 0, 0);
        var normalized = NormalizeSemver(value);
        if (normalized is null)
        {
            return false;
        }

        var core = normalized[0] is 'v' or 'V' ? normalized[1..] : normalized;
        var dash = core.IndexOf('-');
        if (dash >= 0)
        {
            core = core[..dash];
        }

        return Version.TryParse(core, out version!);
    }

    [GeneratedRegex(@"^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Semver();

    [GeneratedRegex(@"^(relay|sensor)-([0-9]+)\.([0-9]+)\.([0-9]+)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Firmware();

    [GeneratedRegex(@"^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Hex();
}
