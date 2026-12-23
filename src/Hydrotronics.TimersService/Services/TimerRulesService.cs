using System.Globalization;
using Hydrotronics.TimersService.Contracts;
using Hydrotronics.TimersService.Data;
using Hydrotronics.TimersService.Domain;
using Hydrotronics.TimersService.Exceptions;
using Hydrotronics.TimersService.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Hydrotronics.TimersService.Services;

public sealed class TimerRulesService(
    TimersDbContext db,
    SettingsService settings,
    IActuatorCatalog actuators,
    IManualOverrideCatalog overrides,
    ITimerRulesChangeSink changes,
    TimerRulesVersion version)
{
    public const int MaxBatchRules = 100;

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
        var validated = await ValidateWriteAsync(request, null, cancellationToken);
        var existing = await LoadEvaluatedAsync(cancellationToken);
        TimerRuleValidator.EnsureNoOverlap(validated, existing);
        var now = DateTimeOffset.UtcNow;
        var entity = RuleMapper.ToEntity(validated, now);
        db.Rules.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        await NotifyAsync([entity.Id], cancellationToken);
        return RuleMapper.ToDto(entity);
    }

    public async Task<TimerRuleDto> UpdateAsync(Guid id, TimerRuleWriteRequest request, CancellationToken cancellationToken)
    {
        var entity = await db.Rules.FirstOrDefaultAsync(rule => rule.Id == id, cancellationToken)
            ?? throw new TimersNotFoundException("Timer rule not found.");
        var validated = await ValidateWriteAsync(request, id, cancellationToken);
        var existing = await LoadEvaluatedAsync(cancellationToken);
        TimerRuleValidator.EnsureNoOverlap(validated, existing);
        var now = DateTimeOffset.UtcNow;
        var replacement = RuleMapper.ToEntity(validated, now, entity.CreatedAtUtc);
        db.Entry(entity).CurrentValues.SetValues(replacement);
        await db.SaveChangesAsync(cancellationToken);
        await NotifyAsync([entity.Id], cancellationToken);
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
        await NotifyAsync([entity.Id], cancellationToken);
        return RuleMapper.ToDto(entity);
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        var entity = await db.Rules.FirstOrDefaultAsync(rule => rule.Id == id, cancellationToken)
            ?? throw new TimersNotFoundException("Timer rule not found.");
        db.Rules.Remove(entity);
        await db.SaveChangesAsync(cancellationToken);
        await NotifyAsync([id], cancellationToken);
    }

    public async Task<TimerRuleBatchResultDto> BatchAsync(TimerRuleBatchRequest request, CancellationToken cancellationToken)
    {
        var rules = request.Rules ?? [];
        if (rules.Count == 0)
        {
            throw new TimersValidationException("rules must include at least one rule.", new Dictionary<string, string[]>
            {
                ["rules"] = ["rules must include at least one rule."]
            });
        }

        if (rules.Count > MaxBatchRules)
        {
            throw new TimersValidationException($"rules cannot contain more than {MaxBatchRules} items.", new Dictionary<string, string[]>
            {
                ["rules"] = [$"rules cannot contain more than {MaxBatchRules} items."]
            });
        }

        var replace = NormalizeReplace(request.ReplaceExisting);
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var validated = new List<EvaluatedRule>();
        for (var i = 0; i < rules.Count; i++)
        {
            try
            {
                validated.Add(await ValidateWriteAsync(rules[i], null, cancellationToken, $"rules[{i}]"));
            }
            catch (TimersValidationException ex)
            {
                if (ex.Errors is { Count: > 0 })
                {
                    foreach (var pair in ex.Errors)
                    {
                        errors[pair.Key] = pair.Value;
                    }
                }
                else
                {
                    errors[$"rules[{i}]"] = [ex.Message];
                }
            }
        }

        if (errors.Count > 0)
        {
            throw new TimersValidationException("One or more rules are invalid.", errors);
        }

        var existingRows = await db.Rules.ToListAsync(cancellationToken);
        var existing = existingRows.Select(RuleMapper.ToEvaluated).ToList();
        var deletedIds = SelectReplaced(existing, validated, replace);
        var remaining = existing.Where(rule => !deletedIds.Contains(rule.Id)).ToList();
        var postReplace = remaining.Concat(validated).ToList();

        var overlapErrors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var conflictingIds = new HashSet<Guid>();
        var conflictingIndexes = new HashSet<int>();
        for (var i = 0; i < validated.Count; i++)
        {
            var candidate = validated[i];
            if (!candidate.Enabled)
            {
                continue;
            }

            var hits = postReplace
                .Where(rule => rule.Enabled && rule.Id != candidate.Id && TimerRuleEvaluator.Overlaps(candidate, rule))
                .ToList();
            if (hits.Count == 0)
            {
                continue;
            }

            conflictingIndexes.Add(i);
            foreach (var hit in hits)
            {
                conflictingIds.Add(hit.Id);
                var otherIndex = validated.FindIndex(rule => rule.Id == hit.Id);
                if (otherIndex >= 0)
                {
                    conflictingIndexes.Add(otherIndex);
                }
            }

            overlapErrors[$"rules[{i}]"] = [$"Rule '{candidate.Name}' overlaps another enabled rule on {candidate.DeviceKind}."];
        }

        if (overlapErrors.Count > 0)
        {
            overlapErrors["indexes"] = [string.Join(",", conflictingIndexes.OrderBy(index => index))];
            throw new TimersConflictException(
                "One or more batch rules overlap enabled rules on the same device.",
                conflictingIds.Where(id => existing.Any(rule => rule.Id == id)).ToList(),
                overlapErrors);
        }

        var now = DateTimeOffset.UtcNow;
        var createdEntities = validated.Select(rule => RuleMapper.ToEntity(rule, now)).ToList();
        if (!request.DryRun)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            if (deletedIds.Count > 0)
            {
                var toRemove = existingRows.Where(row => deletedIds.Contains(row.Id)).ToList();
                db.Rules.RemoveRange(toRemove);
            }

            db.Rules.AddRange(createdEntities);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            await NotifyAsync(createdEntities.Select(entity => entity.Id).Concat(deletedIds).Distinct().ToList(), cancellationToken);
        }

        return new TimerRuleBatchResultDto
        {
            Created = createdEntities.Select(RuleMapper.ToDto).ToList(),
            Updated = [],
            Deleted = deletedIds.ToList(),
            DryRun = request.DryRun
        };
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
        var zone = ResolveZone(snapshot.Timers.Timezone);
        var nowUtc = DateTimeOffset.UtcNow;
        var localNow = TimeZoneInfo.ConvertTime(nowUtc, zone);
        var today = DateOnly.FromDateTime(localNow.DateTime);
        var activeOverrides = parsed == today
            ? await overrides.ActiveAsync(nowUtc, cancellationToken)
            : [];
        var devices = new List<TimerPreviewDeviceDto>();
        foreach (var kind in kinds)
        {
            var actuatorId = await ResolvePreviewActuatorAsync(rules, kind, cancellationToken);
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
            var overlay = BuildOverrideWindows(activeOverrides, actuatorId, parsed, zone, localNow);
            var segments = TimerRuleEvaluator.PreviewSegments(rules, kind, parsed, overlay)
                .Select(item => new TimerPreviewSegmentDto
                {
                    StartSecond = item.StartSecond,
                    EndSecond = item.EndSecond,
                    On = item.On,
                    Source = item.Source,
                    RuleId = item.RuleId,
                    RuleName = item.RuleName
                })
                .ToList();
            devices.Add(new TimerPreviewDeviceDto
            {
                DeviceKind = kind,
                ActuatorId = actuatorId,
                Intervals = intervals,
                Segments = segments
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
            var actuatorId = await ResolvePreviewActuatorAsync(rules, kind, cancellationToken);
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

    public async Task<IReadOnlyList<V2TimerControlState>> EvaluateControlAsync(DateTimeOffset atUtc, CancellationToken cancellationToken)
    {
        var snapshot = await settings.GetAsync(cancellationToken);
        var zone = ResolveZone(snapshot.Timers.Timezone);
        var local = TimeZoneInfo.ConvertTime(atUtc.ToUniversalTime(), zone);
        var date = DateOnly.FromDateTime(local.DateTime);
        var time = TimeOnly.FromDateTime(local.DateTime);
        var rules = await LoadEvaluatedAsync(cancellationToken);
        var photoperiod = TimerRuleEvaluator.ResolvePhotoperiod(rules, date, time);
        var states = new List<V2TimerControlState>();
        foreach (var kind in DeviceKinds.All)
        {
            var actuatorId = await ResolvePreviewActuatorAsync(rules, kind, cancellationToken);
            var owned = rules.Any(rule => rule.Enabled && (rule.DeviceKind == kind || rule.ActuatorId == actuatorId));
            var winner = TimerRuleEvaluator.Winner(rules, kind, date, time, photoperiod);
            int? remaining = null;
            if (winner is { Applies: true } contribution)
            {
                var rule = rules.FirstOrDefault(item => item.Id == contribution.RuleId);
                if (rule is not null)
                {
                    remaining = TimerRuleEvaluator.RemainingPulseSeconds(rule, date, time, photoperiod);
                }
            }

            states.Add(new V2TimerControlState(
                actuatorId,
                kind,
                owned,
                winner?.DesiredOn ?? false,
                winner?.RuleId,
                winner?.RuleName,
                winner?.Mode,
                remaining));
        }

        return states;
    }

    public async Task<bool> HasEnabledIntervalRulesAsync(CancellationToken cancellationToken)
        => await db.Rules.AsNoTracking().AnyAsync(rule => rule.Enabled && rule.Mode == TimerModes.Interval, cancellationToken);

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

    private async Task<EvaluatedRule> ValidateWriteAsync(
        TimerRuleWriteRequest request,
        Guid? existingId,
        CancellationToken cancellationToken,
        string? prefix = null)
    {
        try
        {
            var validated = TimerRuleValidator.Validate(request, existingId);
            validated.ActuatorId = await ResolveActuatorIdAsync(request.ActuatorId, validated.DeviceKind, cancellationToken);
            return validated;
        }
        catch (TimersValidationException ex) when (prefix is not null)
        {
            var field = FieldFromMessage(ex.Message);
            throw new TimersValidationException(ex.Message, new Dictionary<string, string[]>
            {
                [$"{prefix}.{field}"] = [ex.Message]
            });
        }
    }

    private async Task<Guid> ResolveActuatorIdAsync(Guid? requested, string deviceKind, CancellationToken cancellationToken)
    {
        if (requested is Guid id && id != Guid.Empty)
        {
            var known = await actuators.FindAsync(id, cancellationToken);
            if (known is not null)
            {
                if (!string.Equals(known.DeviceKind, deviceKind, StringComparison.OrdinalIgnoreCase)
                    && DeviceKinds.Normalize(known.DeviceKind) != deviceKind)
                {
                    throw new TimersValidationException($"actuatorId maps to {known.DeviceKind}, which does not match deviceKind {deviceKind}.");
                }

                return known.Id;
            }
        }

        return await actuators.ResolveByKindAsync(deviceKind, cancellationToken);
    }

    private async Task<Guid> ResolvePreviewActuatorAsync(IReadOnlyList<EvaluatedRule> rules, string kind, CancellationToken cancellationToken)
    {
        var fromRule = rules.FirstOrDefault(rule => rule.DeviceKind == kind)?.ActuatorId;
        if (fromRule is Guid id && await actuators.FindAsync(id, cancellationToken) is not null)
        {
            return id;
        }

        return await actuators.ResolveByKindAsync(kind, cancellationToken);
    }

    private async Task NotifyAsync(IReadOnlyList<Guid> changedRuleIds, CancellationToken cancellationToken)
    {
        version.Bump();
        await changes.RulesChangedAsync(changedRuleIds, cancellationToken);
    }

    private async Task<List<EvaluatedRule>> LoadEvaluatedAsync(CancellationToken cancellationToken)
    {
        var rows = await db.Rules.AsNoTracking().ToListAsync(cancellationToken);
        return rows.Select(RuleMapper.ToEvaluated).ToList();
    }

    private static string NormalizeReplace(string? value)
    {
        var text = string.IsNullOrWhiteSpace(value) ? "none" : value.Trim();
        return text.ToLowerInvariant() switch
        {
            "none" => "none",
            "all" => "all",
            "devices" => "devices",
            "devicesanddays" => "devicesAndDays",
            _ => throw new TimersValidationException("replaceExisting must be none, all, devices, or devicesAndDays.", new Dictionary<string, string[]>
            {
                ["replaceExisting"] = ["replaceExisting must be none, all, devices, or devicesAndDays."]
            })
        };
    }

    private static HashSet<Guid> SelectReplaced(IReadOnlyList<EvaluatedRule> existing, IReadOnlyList<EvaluatedRule> incoming, string replace)
    {
        if (replace == "none")
        {
            return [];
        }

        if (replace == "all")
        {
            return existing.Select(rule => rule.Id).ToHashSet();
        }

        var kinds = incoming.Select(rule => rule.DeviceKind).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (replace == "devices")
        {
            return existing.Where(rule => kinds.Contains(rule.DeviceKind)).Select(rule => rule.Id).ToHashSet();
        }

        var deleted = new HashSet<Guid>();
        foreach (var rule in existing)
        {
            foreach (var candidate in incoming.Where(item => item.DeviceKind == rule.DeviceKind))
            {
                if (rule.DaysOfWeek.Any(day => candidate.DaysOfWeek.Contains(day, StringComparer.OrdinalIgnoreCase)))
                {
                    deleted.Add(rule.Id);
                    break;
                }
            }
        }

        return deleted;
    }

    private static List<(int StartSecond, int EndSecond, bool On)> BuildOverrideWindows(
        IReadOnlyList<ManualOverrideSnapshot> active,
        Guid actuatorId,
        DateOnly date,
        TimeZoneInfo zone,
        DateTimeOffset localNow)
    {
        var windows = new List<(int StartSecond, int EndSecond, bool On)>();
        foreach (var item in active.Where(entry => entry.ActuatorId == actuatorId))
        {
            var startLocal = TimeZoneInfo.ConvertTime(item.CreatedAtUtc, zone);
            var startDate = DateOnly.FromDateTime(startLocal.DateTime);
            var startSecond = startDate < date ? 0 : startDate > date ? 86400 : TimeMath.SecondsOfDay(TimeOnly.FromDateTime(startLocal.DateTime));
            int endSecond;
            if (item.ExpiresAtUtc is DateTimeOffset expires)
            {
                var endLocal = TimeZoneInfo.ConvertTime(expires, zone);
                var endDate = DateOnly.FromDateTime(endLocal.DateTime);
                endSecond = endDate > date ? 86400 : endDate < date ? 0 : TimeMath.SecondsOfDay(TimeOnly.FromDateTime(endLocal.DateTime));
            }
            else
            {
                endSecond = 86400;
            }

            if (startDate > date || (item.ExpiresAtUtc is DateTimeOffset expired && DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(expired, zone).DateTime) < date))
            {
                continue;
            }

            _ = localNow;
            if (endSecond > startSecond)
            {
                windows.Add((startSecond, endSecond, item.ForcedOn));
            }
        }

        return windows;
    }

    private static string FieldFromMessage(string message)
    {
        if (message.Contains("daysOfWeek", StringComparison.OrdinalIgnoreCase))
        {
            return "daysOfWeek";
        }

        if (message.Contains("deviceKind", StringComparison.OrdinalIgnoreCase))
        {
            return "deviceKind";
        }

        if (message.Contains("actuatorId", StringComparison.OrdinalIgnoreCase))
        {
            return "actuatorId";
        }

        if (message.Contains("startTime", StringComparison.OrdinalIgnoreCase))
        {
            return "startTime";
        }

        if (message.Contains("endTime", StringComparison.OrdinalIgnoreCase))
        {
            return "endTime";
        }

        if (message.Contains("desiredOn", StringComparison.OrdinalIgnoreCase))
        {
            return "desiredOn";
        }

        if (message.Contains("onSeconds", StringComparison.OrdinalIgnoreCase))
        {
            return "onSeconds";
        }

        if (message.Contains("offSeconds", StringComparison.OrdinalIgnoreCase))
        {
            return "offSeconds";
        }

        if (message.Contains("windowStart", StringComparison.OrdinalIgnoreCase))
        {
            return "windowStart";
        }

        if (message.Contains("windowEnd", StringComparison.OrdinalIgnoreCase))
        {
            return "windowEnd";
        }

        if (message.Contains("mode", StringComparison.OrdinalIgnoreCase))
        {
            return "mode";
        }

        if (message.Contains("name", StringComparison.OrdinalIgnoreCase))
        {
            return "name";
        }

        return "rule";
    }
}

public sealed record V2TimerControlState(
    Guid ActuatorId,
    string DeviceKind,
    bool Owns,
    bool DesiredOn,
    Guid? RuleId,
    string? RuleName,
    string? Mode,
    int? RemainingSeconds);
