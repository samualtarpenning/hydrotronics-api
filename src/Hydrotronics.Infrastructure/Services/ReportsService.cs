using Hydrotronics.Application.Contracts;
using Hydrotronics.Application.Exceptions;
using Hydrotronics.Application.Reports;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hydrotronics.Infrastructure.Services;

public sealed class ReportsService(HydrotronicsDbContext db, TimeProvider time)
{
    public static readonly string[] WiredSources =
    [
        "actuatorCommands",
        "ruleHistory",
        "rssiHistory",
        "mq135History",
        "relayWattage"
    ];

    public async Task<CapabilitiesDto> CapabilitiesAsync(CancellationToken cancellationToken)
    {
        var sources = new List<CapabilitySourceDto>();
        foreach (var id in WiredSources)
        {
            sources.Add(new CapabilitySourceDto
            {
                Id = id,
                Earliest = await EarliestAsync(id, cancellationToken)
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

    private async Task<DateTimeOffset?> EarliestAsync(string id, CancellationToken cancellationToken) => id switch
    {
        "actuatorCommands" => await db.Commands.AsNoTracking().OrderBy(row => row.IssuedAt).Select(row => (DateTimeOffset?)row.IssuedAt).FirstOrDefaultAsync(cancellationToken),
        "ruleHistory" => await db.RuleHistory.AsNoTracking().OrderBy(row => row.At).Select(row => (DateTimeOffset?)row.At).FirstOrDefaultAsync(cancellationToken),
        "rssiHistory" => await db.RssiSamples.AsNoTracking().OrderBy(row => row.At).Select(row => (DateTimeOffset?)row.At).FirstOrDefaultAsync(cancellationToken),
        "mq135History" => await Mq135EarliestAsync(cancellationToken),
        _ => null
    };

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
