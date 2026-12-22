using System.Globalization;
using System.Text.Json;
using Hydrotronics.TimersService.Contracts;
using Hydrotronics.TimersService.Data;
using Hydrotronics.TimersService.Domain;
using Hydrotronics.TimersService.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace Hydrotronics.TimersService.Services;

public sealed class SettingsService(TimersDbContext db)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public static readonly string[] Sections = ["camera", "airQuality", "timers", "network", "general"];

    public async Task<SettingsSnapshotDto> GetAsync(CancellationToken cancellationToken)
    {
        await EnsureDefaultsAsync(cancellationToken);
        return new SettingsSnapshotDto
        {
            Camera = await ReadAsync("camera", Defaults.Camera(), cancellationToken),
            AirQuality = await ReadAsync("airQuality", Defaults.AirQuality(), cancellationToken),
            Timers = await ReadAsync("timers", Defaults.Timers(), cancellationToken),
            Network = await ReadAsync("network", Defaults.Network(), cancellationToken),
            General = await ReadAsync("general", Defaults.General(), cancellationToken)
        };
    }

    public async Task<SettingsSnapshotDto> UpdateAsync(string section, JsonElement body, CancellationToken cancellationToken)
    {
        var key = NormalizeSection(section);
        await EnsureDefaultsAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        switch (key)
        {
            case "camera":
                var camera = Merge(await ReadAsync("camera", Defaults.Camera(), cancellationToken), body.Deserialize<CameraSettingsWriteRequest>(Json) ?? new CameraSettingsWriteRequest());
                Validate(camera);
                camera.UpdatedAtUtc = now;
                await WriteAsync(key, camera, now, cancellationToken);
                break;
            case "airQuality":
                var air = Merge(await ReadAsync("airQuality", Defaults.AirQuality(), cancellationToken), body.Deserialize<AirQualitySettingsWriteRequest>(Json) ?? new AirQualitySettingsWriteRequest());
                Validate(air);
                air.UpdatedAtUtc = now;
                await WriteAsync(key, air, now, cancellationToken);
                break;
            case "timers":
                var timers = Merge(await ReadAsync("timers", Defaults.Timers(), cancellationToken), body.Deserialize<TimersSettingsWriteRequest>(Json) ?? new TimersSettingsWriteRequest());
                Validate(timers);
                timers.UpdatedAtUtc = now;
                await WriteAsync(key, timers, now, cancellationToken);
                break;
            case "network":
                var network = Merge(await ReadAsync("network", Defaults.Network(), cancellationToken), body.Deserialize<NetworkSettingsWriteRequest>(Json) ?? new NetworkSettingsWriteRequest());
                Validate(network);
                network.UpdatedAtUtc = now;
                await WriteAsync(key, network, now, cancellationToken);
                break;
            default:
                var general = Merge(await ReadAsync("general", Defaults.General(), cancellationToken), body.Deserialize<GeneralSettingsWriteRequest>(Json) ?? new GeneralSettingsWriteRequest());
                Validate(general);
                general.UpdatedAtUtc = now;
                await WriteAsync(key, general, now, cancellationToken);
                break;
        }

        return await GetAsync(cancellationToken);
    }

    public async Task EnsureDefaultsAsync(CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        await EnsureAsync("camera", Defaults.Camera(now), now, cancellationToken);
        await EnsureAsync("airQuality", Defaults.AirQuality(now), now, cancellationToken);
        await EnsureAsync("timers", Defaults.Timers(now), now, cancellationToken);
        await EnsureAsync("network", Defaults.Network(now), now, cancellationToken);
        await EnsureAsync("general", Defaults.General(now), now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    public static string NormalizeSection(string? section)
    {
        var value = (section ?? "").Trim();
        foreach (var known in Sections)
        {
            if (known.Equals(value, StringComparison.OrdinalIgnoreCase))
            {
                return known;
            }
        }

        throw new TimersValidationException("section must be camera, airQuality, timers, network, or general.");
    }

    private async Task EnsureAsync<T>(string section, T value, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await db.Settings.AnyAsync(row => row.Section == section, cancellationToken))
        {
            return;
        }

        db.Settings.Add(new SettingsSectionEntity
        {
            Section = section,
            Json = JsonSerializer.Serialize(value, Json),
            UpdatedAtUtc = now
        });
    }

    private async Task<T> ReadAsync<T>(string section, T fallback, CancellationToken cancellationToken)
    {
        var row = await db.Settings.AsNoTracking().FirstOrDefaultAsync(item => item.Section == section, cancellationToken);
        if (row is null)
        {
            return fallback;
        }

        return JsonSerializer.Deserialize<T>(row.Json, Json) ?? fallback;
    }

    private async Task WriteAsync<T>(string section, T value, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var row = await db.Settings.FirstOrDefaultAsync(item => item.Section == section, cancellationToken);
        if (row is null)
        {
            db.Settings.Add(new SettingsSectionEntity
            {
                Section = section,
                Json = JsonSerializer.Serialize(value, Json),
                UpdatedAtUtc = now
            });
        }
        else
        {
            row.Json = JsonSerializer.Serialize(value, Json);
            row.UpdatedAtUtc = now;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static CameraSettingsDto Merge(CameraSettingsDto current, CameraSettingsWriteRequest request)
    {
        if (request.CaptureTimes is not null)
        {
            current.CaptureTimes = request.CaptureTimes;
        }

        if (request.RetentionDays is int retention)
        {
            current.RetentionDays = retention;
        }

        if (request.LocalStreamUrl is not null)
        {
            current.LocalStreamUrl = request.LocalStreamUrl.Trim();
        }

        return current;
    }

    private static AirQualitySettingsDto Merge(AirQualitySettingsDto current, AirQualitySettingsWriteRequest request)
    {
        if (request.SmoothingWindowMinutes is int smoothing)
        {
            current.SmoothingWindowMinutes = smoothing;
        }

        if (request.BaselineHours is int baseline)
        {
            current.BaselineHours = baseline;
        }

        if (request.EnterAbovePct is double enter)
        {
            current.EnterAbovePct = enter;
        }

        if (request.ExitAbovePct is double exit)
        {
            current.ExitAbovePct = exit;
        }

        if (request.HoldSeconds is int hold)
        {
            current.HoldSeconds = hold;
        }

        return current;
    }

    private static TimersSettingsDto Merge(TimersSettingsDto current, TimersSettingsWriteRequest request)
    {
        if (request.Timezone is not null)
        {
            current.Timezone = request.Timezone.Trim();
        }

        if (request.DefaultPumpMaxRunSeconds is int maxRun)
        {
            current.DefaultPumpMaxRunSeconds = maxRun;
        }

        return current;
    }

    private static NetworkSettingsDto Merge(NetworkSettingsDto current, NetworkSettingsWriteRequest request)
    {
        if (request.LocalSsid is not null)
        {
            current.LocalSsid = request.LocalSsid.Trim();
        }

        if (request.UpdateChannel is not null)
        {
            current.UpdateChannel = request.UpdateChannel.Trim();
        }

        return current;
    }

    private static GeneralSettingsDto Merge(GeneralSettingsDto current, GeneralSettingsWriteRequest request)
    {
        if (request.SiteName is not null)
        {
            current.SiteName = request.SiteName.Trim();
        }

        return current;
    }

    private static void Validate(CameraSettingsDto camera)
    {
        if (camera.CaptureTimes.Count == 0)
        {
            throw new TimersValidationException("captureTimes must include at least one HH:mm time.");
        }

        camera.CaptureTimes = camera.CaptureTimes.Select(time =>
        {
            var parsed = TimeMath.ParseClock(time, "captureTimes");
            return parsed.ToString("HH:mm", CultureInfo.InvariantCulture);
        }).Distinct().ToList();

        if (camera.RetentionDays < 1)
        {
            throw new TimersValidationException("retentionDays must be at least 1.");
        }

        if (camera.LocalStreamUrl.Contains('@', StringComparison.Ordinal) || camera.LocalStreamUrl.Contains("password", StringComparison.OrdinalIgnoreCase))
        {
            throw new TimersValidationException("localStreamUrl must not include credentials.");
        }
    }

    private static void Validate(AirQualitySettingsDto air)
    {
        if (air.SmoothingWindowMinutes < 1)
        {
            throw new TimersValidationException("smoothingWindowMinutes must be at least 1.");
        }

        if (air.BaselineHours < 1)
        {
            throw new TimersValidationException("baselineHours must be at least 1.");
        }

        if (air.EnterAbovePct <= air.ExitAbovePct)
        {
            throw new TimersValidationException("enterAbovePct must be greater than exitAbovePct.");
        }

        if (air.HoldSeconds < 0)
        {
            throw new TimersValidationException("holdSeconds must be 0 or greater.");
        }
    }

    private static void Validate(TimersSettingsDto timers)
    {
        TimerRulesService.ResolveZone(timers.Timezone);
        if (timers.DefaultPumpMaxRunSeconds < 1)
        {
            throw new TimersValidationException("defaultPumpMaxRunSeconds must be at least 1.");
        }
    }

    private static void Validate(NetworkSettingsDto network)
    {
        if (string.IsNullOrWhiteSpace(network.LocalSsid))
        {
            throw new TimersValidationException("localSsid is required.");
        }

        if (string.IsNullOrWhiteSpace(network.UpdateChannel))
        {
            throw new TimersValidationException("updateChannel is required.");
        }
    }

    private static void Validate(GeneralSettingsDto general)
    {
        if (string.IsNullOrWhiteSpace(general.SiteName))
        {
            throw new TimersValidationException("siteName is required.");
        }
    }

    private static class Defaults
    {
        public static CameraSettingsDto Camera(DateTimeOffset? now = null) => new() { UpdatedAtUtc = now ?? DateTimeOffset.UnixEpoch };
        public static AirQualitySettingsDto AirQuality(DateTimeOffset? now = null) => new() { UpdatedAtUtc = now ?? DateTimeOffset.UnixEpoch };
        public static TimersSettingsDto Timers(DateTimeOffset? now = null) => new() { UpdatedAtUtc = now ?? DateTimeOffset.UnixEpoch };
        public static NetworkSettingsDto Network(DateTimeOffset? now = null) => new() { UpdatedAtUtc = now ?? DateTimeOffset.UnixEpoch };
        public static GeneralSettingsDto General(DateTimeOffset? now = null) => new() { UpdatedAtUtc = now ?? DateTimeOffset.UnixEpoch };
    }
}
