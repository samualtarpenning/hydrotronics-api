using Hydrotronics.Application.Aggregation;
using Hydrotronics.Application.Contracts;
using Hydrotronics.Application.Exceptions;
using Hydrotronics.Application.Reports;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hydrotronics.Infrastructure.Services;

public sealed partial class ReportsService(HydrotronicsDbContext db, TimeProvider time)
{
    public static readonly string[] WiredSources =
    [
        "actuatorCommands",
        "ruleHistory",
        "rssiHistory",
        "stages",
        "dosing",
        "harvests",
        "mq135History",
        "relayWattage"
    ];

    public async Task<CapabilitiesDto> CapabilitiesAsync(CancellationToken cancellationToken)
    {
        var sources = new List<CapabilitySourceDto>();
        foreach (var id in WiredSources)
        {
            var stats = await StatsAsync(id, cancellationToken);
            sources.Add(new CapabilitySourceDto
            {
                Id = id,
                Earliest = stats.Earliest,
                Latest = stats.Latest,
                Count24h = stats.Count24h
            });
        }

        return new CapabilitiesDto
        {
            ReportSources = WiredSources.ToList(),
            Sources = sources
        };
    }

    public async Task<ReportPageDto<ActuatorCommandReportDto>> CommandsAsync(
        DateTimeOffset? from,
        DateTimeOffset? to,
        string? actuator,
        int? page,
        int? pageSize,
        CancellationToken cancellationToken)
    {
        var window = ReportQuery.Resolve(time.GetUtcNow(), from, to, page, pageSize);
        var query = db.Commands.AsNoTracking().Where(row => row.IssuedAt >= window.From && row.IssuedAt <= window.To);
        if (!string.IsNullOrWhiteSpace(actuator))
        {
            if (!ReportSources.TryActuator(actuator, out var kind))
            {
                return Empty<ActuatorCommandReportDto>(window);
            }

            var ids = await db.Actuators.AsNoTracking().Where(item => item.Kind == kind).Select(item => item.Id).ToListAsync(cancellationToken);
            query = query.Where(row => ids.Contains(row.ActuatorId));
        }

        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderByDescending(row => row.IssuedAt)
            .ThenByDescending(row => row.Id)
            .Skip((window.Page - 1) * window.PageSize)
            .Take(window.PageSize)
            .ToListAsync(cancellationToken);
        var actuators = await db.Actuators.AsNoTracking().ToDictionaryAsync(item => item.Id, cancellationToken);
        return new ReportPageDto<ActuatorCommandReportDto>
        {
            Items = rows.Select(row => MapCommand(row, actuators.GetValueOrDefault(row.ActuatorId))).ToList(),
            Total = total,
            Page = window.Page,
            PageSize = window.PageSize
        };
    }

    public async Task<ReportPageDto<RuleHistoryDto>> RuleHistoryAsync(
        DateTimeOffset? from,
        DateTimeOffset? to,
        Guid? ruleId,
        int? page,
        int? pageSize,
        CancellationToken cancellationToken)
    {
        var window = ReportQuery.Resolve(time.GetUtcNow(), from, to, page, pageSize);
        var query = db.RuleHistory.AsNoTracking().Where(row => row.At >= window.From && row.At <= window.To);
        if (ruleId is Guid id)
        {
            query = query.Where(row => row.RuleId == id);
        }

        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderByDescending(row => row.At)
            .ThenByDescending(row => row.Id)
            .Skip((window.Page - 1) * window.PageSize)
            .Take(window.PageSize)
            .ToListAsync(cancellationToken);
        return new ReportPageDto<RuleHistoryDto>
        {
            Items = rows.Select(row => new RuleHistoryDto
            {
                Id = row.Id,
                Ts = row.At,
                RuleId = row.RuleId,
                RuleName = row.RuleName,
                Action = row.Action,
                Result = row.Result,
                Reason = row.Reason
            }).ToList(),
            Total = total,
            Page = window.Page,
            PageSize = window.PageSize
        };
    }

    public async Task<ReportPageDto<RssiHistoryDto>> RssiHistoryAsync(
        DateTimeOffset? from,
        DateTimeOffset? to,
        Guid? deviceId,
        string? resolution,
        int? page,
        int? pageSize,
        CancellationToken cancellationToken)
    {
        var window = ReportQuery.Resolve(time.GetUtcNow(), from, to, page, pageSize);
        var hourly = string.Equals(resolution, "hourly", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(resolution)
            && !hourly
            && !string.Equals(resolution, "raw", StringComparison.OrdinalIgnoreCase))
        {
            return Empty<RssiHistoryDto>(window);
        }

        var names = await db.Devices.AsNoTracking().ToDictionaryAsync(item => item.Id, item => item.Name, cancellationToken);
        if (deviceId is Guid unknown && !names.ContainsKey(unknown))
        {
            return Empty<RssiHistoryDto>(window);
        }

        if (hourly)
        {
            var query = db.RssiHourly.AsNoTracking().Where(row => row.HourStart >= window.From && row.HourStart <= window.To);
            if (deviceId is Guid id)
            {
                query = query.Where(row => row.DeviceId == id);
            }

            var total = await query.CountAsync(cancellationToken);
            var rows = await query
                .OrderByDescending(row => row.HourStart)
                .ThenBy(row => row.DeviceId)
                .Skip((window.Page - 1) * window.PageSize)
                .Take(window.PageSize)
                .ToListAsync(cancellationToken);
            return new ReportPageDto<RssiHistoryDto>
            {
                Items = rows.Select(row => new RssiHistoryDto
                {
                    Ts = row.HourStart,
                    DeviceId = row.DeviceId,
                    DeviceName = names.GetValueOrDefault(row.DeviceId) ?? "",
                    RssiDbm = Math.Round(row.AvgDbm, 1),
                    MinDbm = row.MinDbm,
                    MaxDbm = row.MaxDbm
                }).ToList(),
                Total = total,
                Page = window.Page,
                PageSize = window.PageSize
            };
        }

        var raw = db.RssiSamples.AsNoTracking().Where(row => row.At >= window.From && row.At <= window.To);
        if (deviceId is Guid device)
        {
            raw = raw.Where(row => row.DeviceId == device);
        }

        var rawTotal = await raw.CountAsync(cancellationToken);
        var samples = await raw
            .OrderByDescending(row => row.At)
            .ThenByDescending(row => row.Id)
            .Skip((window.Page - 1) * window.PageSize)
            .Take(window.PageSize)
            .ToListAsync(cancellationToken);
        return new ReportPageDto<RssiHistoryDto>
        {
            Items = samples.Select(row => new RssiHistoryDto
            {
                Ts = row.At,
                DeviceId = row.DeviceId,
                DeviceName = names.GetValueOrDefault(row.DeviceId) ?? "",
                RssiDbm = row.RssiDbm
            }).ToList(),
            Total = rawTotal,
            Page = window.Page,
            PageSize = window.PageSize
        };
    }

    public async Task<RelayWattageDto> GetWattageAsync(CancellationToken cancellationToken)
    {
        var rows = await db.RelayWattages.AsNoTracking().ToListAsync(cancellationToken);
        return new RelayWattageDto
        {
            Lights = Watts(rows, "lights"),
            Pump = Watts(rows, "pump"),
            Fan = Watts(rows, "fan"),
            Exhaust = Watts(rows, "exhaust")
        };
    }

    public async Task<RelayWattageDto> PutWattageAsync(RelayWattageDto request, CancellationToken cancellationToken)
    {
        ValidateWatts(request.Lights, "lights");
        ValidateWatts(request.Pump, "pump");
        ValidateWatts(request.Fan, "fan");
        ValidateWatts(request.Exhaust, "exhaust");
        await UpsertWattsAsync("lights", request.Lights, cancellationToken);
        await UpsertWattsAsync("pump", request.Pump, cancellationToken);
        await UpsertWattsAsync("fan", request.Fan, cancellationToken);
        await UpsertWattsAsync("exhaust", request.Exhaust, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return await GetWattageAsync(cancellationToken);
    }

    public async Task<string> CaptureSummaryAsync(CancellationToken cancellationToken)
    {
        var parts = new List<string>();
        foreach (var id in WiredSources)
        {
            var stats = await StatsAsync(id, cancellationToken);
            parts.Add($"{id} count24h={stats.Count24h}");
        }

        return "Report sources recording: " + string.Join(", ", parts);
    }

    public async Task<int> BackfillMq135HourlyAsync(CancellationToken cancellationToken)
    {
        var since = time.GetUtcNow().AddHours(-48);
        var readings = await db.Readings.AsNoTracking()
            .Where(row => row.Metric == SensorMetric.AirQuality && row.RecordedAt >= since)
            .Select(row => new ReadingSample(row.DeviceId, row.Metric, row.Value, row.RecordedAt, row.Quality))
            .ToListAsync(cancellationToken);
        var buckets = HourlyAggregator.Aggregate(readings);
        var written = 0;
        foreach (var bucket in buckets)
        {
            var row = await db.HourlyAggregates.FirstOrDefaultAsync(
                item => item.DeviceId == bucket.DeviceId && item.Metric == bucket.Metric && item.HourStart == bucket.HourStart,
                cancellationToken);
            if (row is null)
            {
                db.HourlyAggregates.Add(new HourlyAggregate
                {
                    DeviceId = bucket.DeviceId,
                    Metric = bucket.Metric,
                    HourStart = bucket.HourStart,
                    Min = bucket.Min,
                    Max = bucket.Max,
                    Average = bucket.Average,
                    SampleCount = bucket.SampleCount
                });
                written++;
            }
        }

        if (written > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return written;
    }

    private async Task<(DateTimeOffset? Earliest, DateTimeOffset? Latest, int Count24h)> StatsAsync(string id, CancellationToken cancellationToken)
    {
        var since = time.GetUtcNow().AddHours(-24);
        return id switch
        {
            "actuatorCommands" => await StampStatsAsync(db.Commands.AsNoTracking().Select(row => row.IssuedAt), since, cancellationToken),
            "ruleHistory" => await StampStatsAsync(db.RuleHistory.AsNoTracking().Select(row => row.At), since, cancellationToken),
            "rssiHistory" => await StampStatsAsync(db.RssiSamples.AsNoTracking().Select(row => row.At), since, cancellationToken),
            "mq135History" => await Mq135StatsAsync(since, cancellationToken),
            "relayWattage" => (null, null, await db.RelayWattages.CountAsync(row => row.Watts != null, cancellationToken)),
            "stages" => await StampStatsAsync(db.StageHistory.AsNoTracking().Select(row => row.StartedAt), since, cancellationToken),
            "dosing" => await StampStatsAsync(db.DosingRecords.AsNoTracking().Select(row => row.At), since, cancellationToken),
            "harvests" => await HarvestStatsAsync(since, cancellationToken),
            _ => (null, null, 0)
        };
    }

    private static async Task<(DateTimeOffset? Earliest, DateTimeOffset? Latest, int Count24h)> StampStatsAsync(
        IQueryable<DateTimeOffset> stamps,
        DateTimeOffset since,
        CancellationToken cancellationToken)
    {
        var earliest = await stamps.OrderBy(row => row).Select(row => (DateTimeOffset?)row).FirstOrDefaultAsync(cancellationToken);
        var latest = await stamps.OrderByDescending(row => row).Select(row => (DateTimeOffset?)row).FirstOrDefaultAsync(cancellationToken);
        var count = await stamps.CountAsync(row => row >= since, cancellationToken);
        return (earliest, latest, count);
    }

    private async Task<(DateTimeOffset? Earliest, DateTimeOffset? Latest, int Count24h)> Mq135StatsAsync(DateTimeOffset since, CancellationToken cancellationToken)
    {
        var readings = db.Readings.AsNoTracking()
            .Where(row => row.Metric == SensorMetric.AirQuality && row.Quality != ReadingQuality.SensorFault)
            .Select(row => row.RecordedAt);
        var hours = db.HourlyAggregates.AsNoTracking()
            .Where(row => row.Metric == SensorMetric.AirQuality)
            .Select(row => row.HourStart);
        var readingStats = await StampStatsAsync(readings, since, cancellationToken);
        var hourStats = await StampStatsAsync(hours, since, cancellationToken);
        var earliest = MinStamp(readingStats.Earliest, hourStats.Earliest);
        var latest = MaxStamp(readingStats.Latest, hourStats.Latest);
        return (earliest, latest, readingStats.Count24h + hourStats.Count24h);
    }

    private static DateTimeOffset? MinStamp(DateTimeOffset? left, DateTimeOffset? right)
        => left is null ? right : right is null ? left : left < right ? left : right;

    private static DateTimeOffset? MaxStamp(DateTimeOffset? left, DateTimeOffset? right)
        => left is null ? right : right is null ? left : left > right ? left : right;

    private async Task<(DateTimeOffset? Earliest, DateTimeOffset? Latest, int Count24h)> HarvestStatsAsync(DateTimeOffset since, CancellationToken cancellationToken)
    {
        var dates = await db.Harvests.AsNoTracking().Select(row => row.Date).ToListAsync(cancellationToken);
        if (dates.Count == 0)
        {
            return (null, null, 0);
        }

        var stamps = dates.Select(date => new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)).ToList();
        var sinceDate = DateOnly.FromDateTime(since.UtcDateTime);
        return (stamps.Min(), stamps.Max(), dates.Count(date => date >= sinceDate));
    }

    private async Task<DateTimeOffset?> Mq135EarliestAsync(CancellationToken cancellationToken)
    {
        var reading = await db.Readings.AsNoTracking()
            .Where(row => row.Metric == SensorMetric.AirQuality && row.Quality != ReadingQuality.SensorFault)
            .OrderBy(row => row.RecordedAt)
            .Select(row => (DateTimeOffset?)row.RecordedAt)
            .FirstOrDefaultAsync(cancellationToken);
        var hourly = await db.HourlyAggregates.AsNoTracking()
            .Where(row => row.Metric == SensorMetric.AirQuality)
            .OrderBy(row => row.HourStart)
            .Select(row => (DateTimeOffset?)row.HourStart)
            .FirstOrDefaultAsync(cancellationToken);
        if (reading is null)
        {
            return hourly;
        }

        if (hourly is null)
        {
            return reading;
        }

        return reading < hourly ? reading : hourly;
    }

    private async Task UpsertWattsAsync(string actuator, double? watts, CancellationToken cancellationToken)
    {
        var row = await db.RelayWattages.FirstOrDefaultAsync(item => item.Actuator == actuator, cancellationToken);
        if (row is null)
        {
            db.RelayWattages.Add(new RelayWattage { Actuator = actuator, Watts = watts });
            return;
        }

        row.Watts = watts;
    }

    private static double? Watts(List<RelayWattage> rows, string actuator)
        => rows.FirstOrDefault(item => item.Actuator == actuator)?.Watts;

    private static void ValidateWatts(double? watts, string actuator)
    {
        if (watts is null)
        {
            return;
        }

        if (watts < 0 || watts > 5000 || double.IsNaN(watts.Value) || double.IsInfinity(watts.Value))
        {
            throw new AppValidationException($"{actuator} watts must be between 0 and 5000.");
        }
    }

    private static ActuatorCommandReportDto MapCommand(ActuatorCommand row, Actuator? actuator)
    {
        var source = string.IsNullOrWhiteSpace(row.ReportSource)
            ? ReportSources.CommandSourceToken(row.Source)
            : row.ReportSource;
        return new ActuatorCommandReportDto
        {
            Id = row.Id,
            Ts = row.IssuedAt,
            Actuator = actuator is null ? "" : ReportSources.ActuatorToken(actuator.Kind),
            State = row.RequestedOn ? "on" : "off",
            Source = source,
            RuleId = row.RuleId,
            User = row.User,
            DeviceId = row.DeviceId,
            Success = row.Succeeded,
            Error = row.Error,
            Detail = string.IsNullOrWhiteSpace(row.Reason) ? null : row.Reason
        };
    }

    private static ReportPageDto<T> Empty<T>(ReportWindow window) => new()
    {
        Items = [],
        Total = 0,
        Page = window.Page,
        PageSize = window.PageSize
    };
}
