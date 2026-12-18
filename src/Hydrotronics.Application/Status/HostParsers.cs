using System.Globalization;
using System.Text.RegularExpressions;

namespace Hydrotronics.Application.Status;

public static partial class HostParsers
{
    public readonly record struct CpuSample(ulong Idle, ulong Total);

    public static double? ParseUptimeSeconds(string? text)
    {
        var first = FirstToken(text);
        return double.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    public static double? ParseLoad1(string? text)
    {
        var first = FirstToken(text);
        return double.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    public static (double? UsedPercent, double? TotalMb) ParseMeminfo(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return (null, null);
        }

        long? totalKb = null;
        long? availableKb = null;
        foreach (var line in text.Split('\n'))
        {
            if (line.StartsWith("MemTotal:", StringComparison.Ordinal))
            {
                totalKb = ParseKb(line);
            }
            else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal))
            {
                availableKb = ParseKb(line);
            }
        }

        if (totalKb is null or <= 0 || availableKb is null)
        {
            return (null, null);
        }

        var used = Math.Max(0, totalKb.Value - availableKb.Value);
        return (100.0 * used / totalKb.Value, totalKb.Value / 1024.0);
    }

    public static CpuSample? ParseCpu(string? stat)
    {
        if (string.IsNullOrWhiteSpace(stat))
        {
            return null;
        }

        var line = stat.Split('\n').FirstOrDefault(l => l.StartsWith("cpu ", StringComparison.Ordinal));
        if (line is null)
        {
            return null;
        }

        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 5)
        {
            return null;
        }

        ulong total = 0;
        ulong idle = 0;
        var fields = Math.Min(parts.Length - 1, 8);
        for (var i = 1; i <= fields; i++)
        {
            if (!ulong.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var sample))
            {
                return null;
            }

            total += sample;
            if (i is 4 or 5)
            {
                idle += sample;
            }
        }

        return new CpuSample(idle, total);
    }

    public static double? CpuPercent(CpuSample previous, CpuSample current)
    {
        var total = current.Total - previous.Total;
        if (total == 0)
        {
            return null;
        }

        var idle = current.Idle <= previous.Idle ? 0 : current.Idle - previous.Idle;
        if (idle > total)
        {
            idle = total;
        }

        return 100.0 * (total - idle) / total;
    }

    public static (bool? Throttled, bool? UnderVoltage) ParseThrottled(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return (null, null);
        }

        var match = ThrottledRegex().Match(text);
        if (!match.Success || !uint.TryParse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var flags))
        {
            return (null, null);
        }

        var underVoltage = (flags & 0x1) != 0;
        var throttled = (flags & 0xE) != 0;
        return (throttled, underVoltage);
    }

    public static (string? Iface, int? Dbm) ParseProcWireless(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return (null, null);
        }

        foreach (var line in text.Split('\n'))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0 || line.Contains("face", StringComparison.Ordinal))
            {
                continue;
            }

            var iface = line[..colon].Trim();
            var rest = line[(colon + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (rest.Length < 3)
            {
                continue;
            }

            var level = rest[2].TrimEnd('.');
            if (int.TryParse(level, NumberStyles.Integer, CultureInfo.InvariantCulture, out var dbm))
            {
                return (iface, dbm);
            }
        }

        return (null, null);
    }

    public static (string? Ssid, int? Dbm) ParseIwLink(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return (null, null);
        }

        string? ssid = null;
        int? dbm = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("SSID:", StringComparison.OrdinalIgnoreCase))
            {
                ssid = line[5..].Trim();
            }
            else if (line.StartsWith("signal:", StringComparison.OrdinalIgnoreCase))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var signal))
                {
                    dbm = signal;
                }
            }
        }

        return (ssid, dbm);
    }

    public static bool? ParseTimedatectl(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var value = text.Trim();
        if (value.Equals("yes", StringComparison.OrdinalIgnoreCase) || value.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (value.Equals("no", StringComparison.OrdinalIgnoreCase) || value.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return null;
    }

    private static string? FirstToken(string? text)
        => string.IsNullOrWhiteSpace(text) ? null : text.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();

    private static long? ParseKb(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var kb) ? kb : null;
    }

    [GeneratedRegex(@"throttled=0x([0-9a-fA-F]+)", RegexOptions.CultureInvariant)]
    private static partial Regex ThrottledRegex();
}
