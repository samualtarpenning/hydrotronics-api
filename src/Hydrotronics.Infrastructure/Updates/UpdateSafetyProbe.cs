using System.Text.Json;
using Hydrotronics.Application.Control;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Options;
using Hydrotronics.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Hydrotronics.Infrastructure.Updates;

public sealed class UpdateSafetySnapshot
{
    public bool ActuatorsBusy { get; set; }
    public bool FailSafeHold { get; set; }
    public string? Reason { get; set; }
}

public sealed class UpdateSafetyProbe(
    HydrotronicsDbContext db,
    TimeProvider time,
    IV2TimerControlSource v2Timers,
    IConfiguration configuration,
    IHttpClientFactory httpFactory,
    IOptions<AuthOptions> auth)
{
    public async Task<UpdateSafetySnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var actuators = await db.Actuators.AsNoTracking().ToListAsync(cancellationToken);
        var overrides = await db.Overrides.AsNoTracking()
            .Where(item => item.ClearedAt == null && (item.ExpiresAt == null || item.ExpiresAt > now))
            .ToListAsync(cancellationToken);
        var shots = await db.OneShots.AsNoTracking()
            .Where(item => item.CancelledAt == null && item.EndsAt > now)
            .ToListAsync(cancellationToken);
        var cycles = await db.Cycles.AsNoTracking().Where(item => item.Enabled).ToListAsync(cancellationToken);
        var latches = await db.SafetyLatches.AsNoTracking()
            .Where(item => item.State != LatchState.Cleared)
            .ToListAsync(cancellationToken);

        var snapshot = new UpdateSafetySnapshot();
        if (latches.Count > 0 || actuators.Any(item => item.MaxRunLatched))
        {
            snapshot.FailSafeHold = true;
            snapshot.Reason = "A safety latch or fail-safe hold is active.";
        }

        if (actuators.Any(item => item.LastCommandSource is CommandSource.FailSafe or CommandSource.Interlock or CommandSource.SafeOff))
        {
            snapshot.FailSafeHold = true;
            snapshot.Reason ??= "An interlock or fail-safe is holding an actuator.";
        }

        var timedOn = actuators.Any(item => item.IsOn && item.DesiredExpiresUtc is DateTimeOffset expires && expires > now);
        var pulse = actuators.Any(item => item.IsOn && cycles.Any(cycle => cycle.ActuatorId == item.Id));
        var v2Pulse = actuators.Any(item => item.IsOn && item.LastCommandSource == CommandSource.TimerRule);
        var manual = overrides.Count > 0;
        var shot = shots.Count > 0;
        var dueSoon = shots.Any(item => item.EndsAt <= now.AddMinutes(2))
            || actuators.Any(item => item.DesiredExpiresUtc is DateTimeOffset due && due > now && due <= now.AddMinutes(2));

        var v2Busy = await V2TimersBusyAsync(now, cancellationToken);
        if (timedOn || pulse || v2Pulse || manual || shot || dueSoon || v2Busy)
        {
            snapshot.ActuatorsBusy = true;
            snapshot.Reason ??= "A relay, pump, lights pulse, v2 timer, override, or upcoming timer transition is active.";
        }

        return snapshot;
    }

    private async Task<bool> V2TimersBusyAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var current = await ReadV2Async(now, cancellationToken);
        if (current.Any(item => item.Owns && item.DesiredOn && string.Equals(item.Mode, "Interval", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (current.Any(item => item.Owns && item.RemainingSeconds is int remain && remain <= 120))
        {
            return true;
        }

        var soon = await ReadV2Async(now.AddMinutes(2), cancellationToken);
        foreach (var item in current)
        {
            var later = soon.FirstOrDefault(other => other.ActuatorId == item.ActuatorId);
            if (later is null)
            {
                continue;
            }

            if (item.Owns != later.Owns || item.DesiredOn != later.DesiredOn)
            {
                return true;
            }
        }

        return false;
    }

    private async Task<IReadOnlyList<V2TimerSignal>> ReadV2Async(DateTimeOffset atUtc, CancellationToken cancellationToken)
    {
        var remote = configuration["TimersService:BaseUrl"];
        if (string.IsNullOrWhiteSpace(remote))
        {
            return await v2Timers.EvaluateAsync(atUtc, cancellationToken);
        }

        try
        {
            var client = httpFactory.CreateClient(TimersBridgeClient.Name);
            using var request = new HttpRequestMessage(HttpMethod.Get, remote.TrimEnd('/') + "/api/v2/timers/evaluate?atUtc=" + Uri.EscapeDataString(atUtc.UtcDateTime.ToString("O")));
            request.Headers.TryAddWithoutValidation("X-Api-Key", auth.Value.ApiKey);
            using var response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return [];
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (!document.RootElement.TryGetProperty("devices", out var devices) || devices.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var signals = new List<V2TimerSignal>();
            foreach (var item in devices.EnumerateArray())
            {
                var actuatorId = item.TryGetProperty("actuatorId", out var id) && id.TryGetGuid(out var guid) ? guid : Guid.Empty;
                Guid? ruleId = item.TryGetProperty("ruleId", out var rule) && rule.ValueKind == JsonValueKind.String && Guid.TryParse(rule.GetString(), out var parsed)
                    ? parsed
                    : null;
                signals.Add(new V2TimerSignal(
                    actuatorId,
                    ruleId is not null,
                    item.TryGetProperty("desiredOn", out var on) && on.ValueKind == JsonValueKind.True,
                    ruleId,
                    item.TryGetProperty("ruleName", out var name) ? name.GetString() : null,
                    item.TryGetProperty("mode", out var mode) ? mode.GetString() : null,
                    null));
            }

            return signals;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or NotSupportedException)
        {
            return [];
        }
    }
}

file static class TimersBridgeClient
{
    public const string Name = "TimersService";
}
