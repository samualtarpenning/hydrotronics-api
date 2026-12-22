using System.Globalization;
using Hydrotronics.TimersService.Contracts;
using Hydrotronics.TimersService.Data;
using Hydrotronics.TimersService.Domain;
using Hydrotronics.TimersService.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace Hydrotronics.TimersService.Services;

public sealed class TimerRulesService(TimersDbContext db, SettingsService settings)
{
    public async Task<List<TimerRuleDto>> ListAsync(string? deviceKind, Guid? actuatorId, CancellationToken cancellationToken)
    {
        var query = db.Rules.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(deviceKind))
        {
            var kind = DeviceKinds.Normalize(deviceKind);
            query = query.Where(rule => rule.DeviceKind == kind);
        }

        if (actuatorId is Guid id && id != Guid.Empty)
        {
            query = query.Where(rule => rule.ActuatorId == id);
        }

        var rows = await query.OrderBy(rule => rule.DeviceKind).ThenByDescending(rule => rule.Priority).ThenBy(rule => rule.Name).ToListAsync(cancellationToken);
        return rows.Select(RuleMapper.ToDto).ToList();
    }

    public async Task<TimerRuleDto> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var row = await db.Rules.AsNoTracking().FirstOrDefaultAsync(rule => rule.Id == id, cancellationToken)
            ?? throw new TimersNotFoundException("Timer rule not found.");
        return RuleMapper.ToDto(row);
    }

    public async Task<TimerRuleDto> CreateAsync(TimerRuleWriteRequest request, CancellationToken cancellationToken)
    {
        var validated = TimerRuleValidator.Validate(request);
        var existing = await LoadEvaluatedAsync(cancellationToken);
        TimerRuleValidator.EnsureNoOverlap(validated, existing);
        var now = DateTimeOffset.UtcNow;
        var entity = RuleMapper.ToEntity(validated, now);
        db.Rules.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        return RuleMapper.ToDto(entity);
    }

    public async Task<TimerRuleDto> UpdateAsync(Guid id, TimerRuleWriteRequest request, CancellationToken cancellationToken)
    {
        var entity = await db.Rules.FirstOrDefaultAsync(rule => rule.Id == id, cancellationToken)
            ?? throw new TimersNotFoundException("Timer rule not found.");
        var validated = TimerRuleValidator.Validate(request, id);
        var existing = await LoadEvaluatedAsync(cancellationToken);
        TimerRuleValidator.EnsureNoOverlap(validated, existing);
        var now = DateTimeOffset.UtcNow;
        var replacement = RuleMapper.ToEntity(validated, now, entity.CreatedAtUtc);
        db.Entry(entity).CurrentValues.SetValues(replacement);
        await db.SaveChangesAsync(cancellationToken);
        return RuleMapper.ToDto(entity);
    }

    public async Task<TimerRuleDto> SetEnabledAsync(Guid id, bool enabled, CancellationToken cancellationToken)
    {
        var entity = await db.Rules.FirstOrDefaultAsync(rule => rule.Id == id, cancellationToken)
            ?? throw new TimersNotFoundException("Timer rule not found.");
        var evaluated = RuleMapper.ToEvaluated(entity);
        evaluated.Enabled = enabled;
        var existing = await LoadEvaluatedAsync(cancellationToken);
        TimerRuleValidator.EnsureNoOverlap(evaluated, existing);
        entity.Enabled = enabled;
        entity.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        return RuleMapper.ToDto(entity);
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        var entity = await db.Rules.FirstOrDefaultAsync(rule => rule.Id == id, cancellationToken)
            ?? throw new TimersNotFoundException("Timer rule not found.");
        db.Rules.Remove(entity);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<TimerPreviewDto> PreviewAsync(string? date, string? deviceKind, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(date) || !DateOnly.TryParseExact(date.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            throw new TimersValidationException("date must be YYYY-MM-DD.");
        }

        var snapshot = await settings.GetAsync(cancellationToken);
        var rules = await LoadEvaluatedAsync(cancellationToken);
        var kinds = string.IsNullOrWhiteSpace(deviceKind) ? DeviceKinds.All : [DeviceKinds.Normalize(deviceKind)];
        var devices = new List<TimerPreviewDeviceDto>();
        foreach (var kind in kinds)
        {
            var actuatorId = rules.FirstOrDefault(rule => rule.DeviceKind == kind)?.ActuatorId ?? DeviceKinds.DefaultActuatorId(kind);
            var intervals = TimerRuleEvaluator.PreviewDay(rules, kind, parsed)
                .Select(item => new TimerPreviewIntervalDto
                {
                    StartTime = TimeMath.FormatClock(TimeMath.FromSeconds(item.StartSecond)),
                    EndTime = item.EndSecond >= 86400 ? "24:00:00" : TimeMath.FormatClock(TimeMath.FromSeconds(item.EndSecond)),
                    RuleId = item.Contribution.RuleId,
                    RuleName = item.Contribution.RuleName,
                    Mode = item.Contribution.Mode,
                    DesiredOn = item.Contribution.DesiredOn
                })
                .ToList();
            devices.Add(new TimerPreviewDeviceDto
            {
                DeviceKind = kind,
                ActuatorId = actuatorId,
                Intervals = intervals
            });
        }

        return new TimerPreviewDto
        {
            Date = parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TimeZone = snapshot.Timers.Timezone,
            Devices = devices
        };
    }

    public async Task<TimerEvaluateDto> EvaluateAsync(DateTimeOffset? atUtc, CancellationToken cancellationToken)
    {
        if (atUtc is null)
        {
            throw new TimersValidationException("atUtc is required.");
        }

        var instant = atUtc.Value.ToUniversalTime();
        var snapshot = await settings.GetAsync(cancellationToken);
        var zone = ResolveZone(snapshot.Timers.Timezone);
        var local = TimeZoneInfo.ConvertTime(instant, zone);
        var date = DateOnly.FromDateTime(local.DateTime);
        var time = TimeOnly.FromDateTime(local.DateTime);
        var rules = await LoadEvaluatedAsync(cancellationToken);
        var photoperiod = TimerRuleEvaluator.ResolvePhotoperiod(rules, date, time);
        var devices = new List<TimerDeviceStateDto>();
        foreach (var kind in DeviceKinds.All)
        {
            var actuatorId = rules.FirstOrDefault(rule => rule.DeviceKind == kind)?.ActuatorId ?? DeviceKinds.DefaultActuatorId(kind);
            var winner = TimerRuleEvaluator.Winner(rules, kind, date, time, photoperiod);
            devices.Add(new TimerDeviceStateDto
            {
                DeviceKind = kind,
                ActuatorId = actuatorId,
                DesiredOn = winner?.DesiredOn ?? false,
                RuleId = winner?.RuleId,
                RuleName = winner?.RuleName,
                Mode = winner?.Mode,
                Priority = winner?.Priority ?? 0
            });
        }

        return new TimerEvaluateDto
        {
            AtUtc = instant,
            TimeZone = snapshot.Timers.Timezone,
            Devices = devices
        };
    }

    public static TimeZoneInfo ResolveZone(string timezone)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timezone);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw new TimersValidationException($"Unknown timezone '{timezone}'.");
        }
    }

    private async Task<List<EvaluatedRule>> LoadEvaluatedAsync(CancellationToken cancellationToken)
    {
        var rows = await db.Rules.AsNoTracking().ToListAsync(cancellationToken);
        return rows.Select(RuleMapper.ToEvaluated).ToList();
    }
}
