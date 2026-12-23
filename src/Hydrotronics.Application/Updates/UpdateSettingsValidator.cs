using System.Globalization;

namespace Hydrotronics.Application.Updates;

public static class UpdateSettingsValidator
{
    public static readonly string[] AutoCheckValues = ["off", "hourly", "daily", "weekly"];
    public static readonly string[] BusyPolicies = ["wait", "skip", "proceed"];

    public static UpdateSettingsDto Defaults() => new()
    {
        AutoCheck = "daily",
        InstallWindow = new UpdateInstallWindowDto
        {
            Start = "02:00",
            End = "04:00",
            TimeZone = "America/Chicago"
        },
        AutoInstall = false,
        SkipWhileActuatorsBusy = true,
        BusyPolicy = "wait",
        BusyWaitMaxMinutes = 30,
        Channel = "stable"
    };

    public static UpdateSettingsDto Validate(UpdateSettingsDto? settings)
    {
        if (settings is null)
        {
            throw new UpdateProblemException(UpdateCodes.InvalidSettings, "Update settings body is required.");
        }

        var autoCheck = (settings.AutoCheck ?? "").Trim().ToLowerInvariant();
        if (!AutoCheckValues.Contains(autoCheck, StringComparer.Ordinal))
        {
            throw new UpdateProblemException(UpdateCodes.InvalidSettings, "autoCheck must be off, hourly, daily, or weekly.");
        }

        var busyPolicy = (settings.BusyPolicy ?? "").Trim().ToLowerInvariant();
        if (!BusyPolicies.Contains(busyPolicy, StringComparer.Ordinal))
        {
            throw new UpdateProblemException(UpdateCodes.InvalidSettings, "busyPolicy must be wait, skip, or proceed.");
        }

        if (settings.BusyWaitMaxMinutes is < 1 or > 24 * 60)
        {
            throw new UpdateProblemException(UpdateCodes.InvalidSettings, "busyWaitMaxMinutes must be between 1 and 1440.");
        }

        var channel = (settings.Channel ?? "").Trim().ToLowerInvariant();
        if (channel != "stable")
        {
            throw new UpdateProblemException(UpdateCodes.InvalidSettings, "channel must be stable.");
        }

        UpdateInstallWindowDto? window = null;
        if (settings.InstallWindow is not null)
        {
            window = ValidateWindow(settings.InstallWindow);
        }

        return new UpdateSettingsDto
        {
            AutoCheck = autoCheck,
            InstallWindow = window,
            AutoInstall = settings.AutoInstall,
            SkipWhileActuatorsBusy = settings.SkipWhileActuatorsBusy,
            BusyPolicy = busyPolicy,
            BusyWaitMaxMinutes = settings.BusyWaitMaxMinutes,
            Channel = channel
        };
    }

    public static bool IsInsideWindow(UpdateSettingsDto settings, DateTimeOffset utcNow)
    {
        if (settings.InstallWindow is null)
        {
            return true;
        }

        var zone = ResolveZone(settings.InstallWindow.TimeZone);
        var local = TimeZoneInfo.ConvertTime(utcNow, zone);
        var start = ParseClock(settings.InstallWindow.Start, "installWindow.start");
        var end = ParseClock(settings.InstallWindow.End, "installWindow.end");
        var now = TimeOnly.FromDateTime(local.DateTime);
        if (start == end)
        {
            return true;
        }

        if (start < end)
        {
            return now >= start && now < end;
        }

        return now >= start || now < end;
    }

    public static DateTimeOffset NextAutoCheckUtc(UpdateSettingsDto settings, DateTimeOffset utcNow, DateTimeOffset? lastCheckedUtc)
    {
        var zone = ResolveZone(settings.InstallWindow?.TimeZone ?? "America/Chicago");
        return settings.AutoCheck switch
        {
            "off" => DateTimeOffset.MaxValue,
            "hourly" => (lastCheckedUtc ?? utcNow).AddHours(1),
            "weekly" => NextWindowStart(settings, utcNow, zone, weekly: true),
            _ => NextWindowStart(settings, utcNow, zone, weekly: false)
        };
    }

    private static DateTimeOffset NextWindowStart(UpdateSettingsDto settings, DateTimeOffset utcNow, TimeZoneInfo zone, bool weekly)
    {
        var local = TimeZoneInfo.ConvertTime(utcNow, zone);
        var clock = settings.InstallWindow is null
            ? new TimeOnly(3, 0)
            : ParseClock(settings.InstallWindow.Start, "installWindow.start");
        var candidateLocal = new DateTime(local.Year, local.Month, local.Day, clock.Hour, clock.Minute, 0, DateTimeKind.Unspecified);
        if (local.DateTime >= candidateLocal)
        {
            candidateLocal = candidateLocal.AddDays(weekly ? 7 : 1);
        }

        var unspecified = DateTime.SpecifyKind(candidateLocal, DateTimeKind.Unspecified);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(unspecified, zone), TimeSpan.Zero);
    }

    private static UpdateInstallWindowDto ValidateWindow(UpdateInstallWindowDto window)
    {
        var start = ParseClock(window.Start, "installWindow.start");
        var end = ParseClock(window.End, "installWindow.end");
        var zoneId = string.IsNullOrWhiteSpace(window.TimeZone) ? "America/Chicago" : window.TimeZone.Trim();
        _ = ResolveZone(zoneId);
        return new UpdateInstallWindowDto
        {
            Start = start.ToString("HH:mm", CultureInfo.InvariantCulture),
            End = end.ToString("HH:mm", CultureInfo.InvariantCulture),
            TimeZone = zoneId
        };
    }

    public static TimeOnly ParseClock(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value)
            || !TimeOnly.TryParseExact(value.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            throw new UpdateProblemException(UpdateCodes.InvalidSettings, $"{field} must be HH:mm.");
        }

        return parsed;
    }

    public static TimeZoneInfo ResolveZone(string? timeZone)
    {
        var id = string.IsNullOrWhiteSpace(timeZone) ? "America/Chicago" : timeZone.Trim();
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw new UpdateProblemException(UpdateCodes.InvalidSettings, $"installWindow.timeZone '{id}' is not a known time zone.");
        }
    }
}
