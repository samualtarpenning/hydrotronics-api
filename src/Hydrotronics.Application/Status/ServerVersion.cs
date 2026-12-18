using System.Reflection;
using System.Text.RegularExpressions;

namespace Hydrotronics.Application.Status;

public static partial class ServerVersion
{
    public static string Current { get; } = Normalize(InformationalVersion());

    public static string Normalize(string? informationalVersion)
    {
        if (string.IsNullOrWhiteSpace(informationalVersion))
        {
            return "";
        }

        var value = informationalVersion.Trim();
        var plus = value.IndexOf('+');
        if (plus >= 0)
        {
            value = value[..plus].Trim();
        }

        if (value.Length == 0)
        {
            return "";
        }

        var core = value[0] is 'v' or 'V' ? value[1..] : value;
        return Semver().IsMatch(core) ? "v" + core : value;
    }

    private static string? InformationalVersion()
        => typeof(ServerVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

    [GeneratedRegex(@"^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Semver();
}
