using Hydrotronics.Application.Exceptions;

namespace Hydrotronics.Application.Devices;

public static class DeviceHost
{
    public static string Normalize(string? host)
    {
        if (!TryNormalize(host, out var normalized, out var error))
        {
            throw new AppValidationException(error);
        }

        return normalized;
    }

    public static bool TryNormalize(string? host, out string normalized, out string error)
    {
        normalized = "";
        error = "Device host is invalid.";
        if (string.IsNullOrWhiteSpace(host))
        {
            error = "Device name and host are required.";
            return false;
        }

        var trimmed = host.Trim();
        if (trimmed.Contains(' ', StringComparison.Ordinal) || trimmed.Contains('\t', StringComparison.Ordinal))
        {
            return false;
        }

        var candidate = HasScheme(trimmed) ? trimmed : "http://" + trimmed;
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri)
            || !IsAllowedScheme(uri.Scheme)
            || string.IsNullOrWhiteSpace(uri.Host))
        {
            return false;
        }

        normalized = candidate;
        return true;
    }

    /// <summary>
    /// Prefixes <c>http://</c> when the stored host has no scheme. Used when building request URIs
    /// so a scheme-less address already in the database can still be contacted.
    /// </summary>
    public static string ForRequest(string host)
    {
        if (TryNormalize(host, out var normalized, out _))
        {
            return normalized;
        }

        var trimmed = (host ?? "").Trim();
        if (trimmed.Length == 0)
        {
            return trimmed;
        }

        return HasScheme(trimmed) ? trimmed : "http://" + trimmed;
    }

    private static bool HasScheme(string host) => host.Contains("://", StringComparison.Ordinal);

    private static bool IsAllowedScheme(string scheme)
        => scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
           || scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
           || scheme.Equals("simulated", StringComparison.OrdinalIgnoreCase);
}
