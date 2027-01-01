using System.Collections.Concurrent;
using Hydrotronics.Application.Aggregation;
using Hydrotronics.Application.Reports;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hydrotronics.Infrastructure.Services;

public sealed class ReportHistoryState
{
    public ConcurrentDictionary<Guid, DateTimeOffset> LastRssiAt { get; } = new();
    public ConcurrentDictionary<string, string> LastRuleOutcome { get; } = new();
}

public sealed class ReportRecorder(HydrotronicsDbContext db, ReportHistoryState state, ILogger<ReportRecorder> logger)
{
    public static readonly TimeSpan RssiMinInterval = TimeSpan.FromMinutes(1);
    public const int RawRssiRetentionDays = 30;
    public const int HourlyRssiRetentionDays = 365;

    public async Task RecordRssiAsync(Device device, int? rssi, DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            if (rssi is not int dbm)
            {
                return;
            }

            if (state.LastRssiAt.TryGetValue(device.Id, out var last) && now - last < RssiMinInterval)
            {
                return;
            }

            db.RssiSamples.Add(new RssiSample
            {
                DeviceId = device.Id,
                At = now,
                RssiDbm = dbm
            });
            await UpsertHourlyAsync(device.Id, now, dbm, cancellationToken);
            state.LastRssiAt[device.Id] = now;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "RSSI recording failed for {Device}. Control continues.", device.Name);
        }
    }

    public void RecordDeviceRelayReport(Actuator actuator, Guid deviceId, bool reportedOn, DateTimeOffset now)
    {
        try
        {
            db.Commands.Add(new ActuatorCommand
            {
                ActuatorId = actuator.Id,
                DeviceId = deviceId,
                RequestedOn = reportedOn,
                Source = CommandSource.None,
                Reason = "Device reported a relay state that differs from the last recorded state.",
                IssuedAt = now,
                Succeeded = true,
                ReportSource = "system"
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Device relay report recording failed for {Actuator}. Control continues.", actuator.Name);
        }
    }

    public async Task RecordRuleAsync(
        Guid? ruleId,
        string? ruleName,
        string actuator,
        bool desiredOn,
        string result,
        string? reason,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        try
        {
            if (ruleId is not Guid id || id == Guid.Empty)
            {
                return;
            }

            var action = desiredOn ? "on" : "off";
            var key = id.ToString("N") + ":" + actuator;
            var stamp = result + ":" + action + ":" + (reason ?? "");
            if (state.LastRuleOutcome.TryGetValue(key, out var previous) && previous == stamp)
            {
                return;
            }

            var name = string.IsNullOrWhiteSpace(ruleName) ? id.ToString() : ruleName.Trim();
            db.RuleHistory.Add(new RuleHistoryEntry
            {
                At = now,
                RuleId = id,
                RuleName = name,
                Action = action,
                Result = result,
                Reason = reason,
                Actuator = actuator
            });
            state.LastRuleOutcome[key] = stamp;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Rule history recording failed. Control continues.");
        }

        await Task.CompletedTask;
        _ = cancellationToken;
    }

    public async Task PruneAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var rawCutoff = now.AddDays(-RawRssiRetentionDays);
        var hourlyCutoff = now.AddDays(-HourlyRssiRetentionDays);
        await db.RssiSamples.Where(row => row.At < rawCutoff).ExecuteDeleteAsync(cancellationToken);
        await db.RssiHourly.Where(row => row.HourStart < hourlyCutoff).ExecuteDeleteAsync(cancellationToken);
    }

    private async Task UpsertHourlyAsync(Guid deviceId, DateTimeOffset at, int dbm, CancellationToken cancellationToken)
    {
        var hour = HourlyAggregator.FloorToHour(at);
        var row = await db.RssiHourly.FirstOrDefaultAsync(item => item.DeviceId == deviceId && item.HourStart == hour, cancellationToken);
        if (row is null)
        {
            db.RssiHourly.Add(new RssiHourly
            {
                DeviceId = deviceId,
                HourStart = hour,
                MinDbm = dbm,
                MaxDbm = dbm,
                AvgDbm = dbm,
                Samples = 1
            });
            return;
        }

        var total = (row.AvgDbm * row.Samples) + dbm;
        row.Samples++;
        row.AvgDbm = total / row.Samples;
        row.MinDbm = Math.Min(row.MinDbm, dbm);
        row.MaxDbm = Math.Max(row.MaxDbm, dbm);
    }
}
