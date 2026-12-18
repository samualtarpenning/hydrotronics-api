using Hydrotronics.Application.Contracts;
using Hydrotronics.Application.Exceptions;
using Hydrotronics.Application.Time;
using Hydrotronics.Infrastructure.Persistence;
using Hydrotronics.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hydrotronics.Infrastructure.Hosting;

public sealed class SystemTimeService(
    HydrotronicsDbContext db,
    TimeProvider time,
    IOsClock osClock,
    ILogger<SystemTimeService> logger) : ISystemTimeService
{
    public static readonly DateTimeOffset EarliestUtc = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset LatestUtc = new(2100, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public async Task<SystemTimeDto> GetAsync(CancellationToken cancellationToken)
        => (await ReadAsync(cancellationToken)).Time;

    public async Task<SystemTimeReading> ReadAsync(CancellationToken cancellationToken)
    {
        var settings = await db.Settings.FirstAsync(cancellationToken);
        var os = await osClock.TryStatusAsync(cancellationToken);
        if (os is not null)
        {
            return new SystemTimeReading
            {
                ClockSyncKnown = true,
                Time = Compose(settings.TimeZoneId, os.Utc, os.NtpEnabled, os.NtpSynchronized)
            };
        }

        var ntp = settings.NtpEnabled;
        var server = time.GetUtcNow();
        if (!ntp && settings.ManualUtcOffsetTicks != 0)
        {
            server += TimeSpan.FromTicks(settings.ManualUtcOffsetTicks);
        }

        return new SystemTimeReading
        {
            ClockSyncKnown = !ntp,
            Time = Compose(settings.TimeZoneId, server, ntp, ntpSynced: false)
        };
    }

    public async Task<SystemTimeDto> UpdateAsync(UpdateSystemTimeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var zoneId = Validate(request);
        var settings = await db.Settings.FirstAsync(cancellationToken);
        var os = await osClock.TryStatusAsync(cancellationToken);
        var ntpEnabled = os?.NtpEnabled ?? settings.NtpEnabled;
        var useNtp = request.UseNtp;
        if (useNtp is null && request.UtcTime is not null)
        {
            useNtp = false;
        }

        if (useNtp == false && ntpEnabled && request.UtcTime is null)
        {
            throw new AppValidationException("UtcTime is required when switching to manual time.");
        }

        if (zoneId is not null)
        {
            settings.TimeZoneId = zoneId;
        }

        if (useNtp == true)
        {
            if (os is not null && !await osClock.TryEnableNtpAsync(cancellationToken))
            {
                throw new ConflictException("NTP could not be enabled on this host.");
            }

            settings.NtpEnabled = true;
            settings.ManualUtcOffsetTicks = 0;
        }
        else if (useNtp == false)
        {
            if (request.UtcTime is DateTimeOffset utc)
            {
                var universal = utc.ToUniversalTime();
                if (os is not null)
                {
                    if (!await osClock.TrySetUtcAsync(universal, cancellationToken))
                    {
                        throw new ConflictException("The host clock could not be set.");
                    }

                    settings.ManualUtcOffsetTicks = 0;
                }
                else
                {
                    settings.ManualUtcOffsetTicks = (universal - time.GetUtcNow()).Ticks;
                }
            }

            settings.NtpEnabled = false;
        }

        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(cancellationToken);
    }

    public async Task EnsureSyncAsync(CancellationToken cancellationToken)
    {
        var os = await osClock.TryStatusAsync(cancellationToken);
        if (os is null || !os.NtpEnabled || os.NtpSynchronized)
        {
            return;
        }

        if (!await osClock.TryEnsureSyncAsync(cancellationToken))
        {
            logger.LogInformation("NTP ensure-sync did not run. The next check will try again.");
        }
    }

    internal static string? Validate(UpdateSystemTimeRequest request)
    {
        var hasZone = request.TimeZoneId is not null;
        var hasNtp = request.UseNtp is not null;
        var hasUtc = request.UtcTime is not null;
        if (!hasZone && !hasNtp && !hasUtc)
        {
            throw new AppValidationException("Provide useNtp, utcTime, or timeZoneId.");
        }

        string? zoneId = null;
        if (hasZone)
        {
            zoneId = request.TimeZoneId!.Trim();
            if (zoneId.Length is 0 or > 64 || !TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out _))
            {
                throw new AppValidationException($"Unknown time zone '{request.TimeZoneId}'.");
            }
        }

        if (request.UtcTime is DateTimeOffset utc)
        {
            var universal = utc.ToUniversalTime();
            if (universal < EarliestUtc || universal > LatestUtc)
            {
                throw new AppValidationException("UtcTime must be between 2020-01-01T00:00:00Z and 2100-01-01T00:00:00Z.");
            }
        }

        return zoneId;
    }

    private static SystemTimeDto Compose(string timeZoneId, DateTimeOffset serverUtc, bool ntpEnabled, bool ntpSynced)
    {
        var zone = GrowClock.Zone(string.IsNullOrWhiteSpace(timeZoneId) ? "UTC" : timeZoneId);
        var universal = serverUtc.ToUniversalTime();
        return new SystemTimeDto
        {
            ServerUtc = universal,
            TimeZoneId = string.IsNullOrWhiteSpace(timeZoneId) ? "UTC" : timeZoneId,
            UtcOffsetSeconds = (int)zone.GetUtcOffset(universal).TotalSeconds,
            NtpEnabled = ntpEnabled,
            NtpSynced = ntpSynced,
            TimeSource = ntpEnabled ? "ntp" : "manual"
        };
    }
}
