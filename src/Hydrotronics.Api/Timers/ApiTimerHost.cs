using Hydrotronics.Application.Control;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Persistence;
using Hydrotronics.Infrastructure.Services;
using Hydrotronics.TimersService.Domain;
using Hydrotronics.TimersService.Hosting;
using Hydrotronics.TimersService.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Hydrotronics.Infrastructure.Options;

namespace Hydrotronics.Api.Timers;

public sealed class MainActuatorCatalog(HydrotronicsDbContext db) : IActuatorCatalog
{
    public async Task<ActuatorCatalogEntry?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        var actuator = await db.Actuators.AsNoTracking().FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        return actuator is null ? null : new ActuatorCatalogEntry(actuator.Id, KindName(actuator.Kind));
    }

    public async Task<Guid> ResolveByKindAsync(string deviceKind, CancellationToken cancellationToken)
    {
        var kind = DeviceKinds.Normalize(deviceKind) switch
        {
            DeviceKinds.Lights => ActuatorKind.Light,
            DeviceKinds.Pump => ActuatorKind.Pump,
            DeviceKinds.Fan => ActuatorKind.Fan,
            _ => ActuatorKind.Exhaust
        };
        var actuator = await db.Actuators.AsNoTracking().FirstOrDefaultAsync(item => item.Kind == kind, cancellationToken);
        return actuator?.Id ?? DeviceKinds.DefaultActuatorId(deviceKind);
    }

    private static string KindName(ActuatorKind kind) => kind switch
    {
        ActuatorKind.Light => DeviceKinds.Lights,
        ActuatorKind.Pump => DeviceKinds.Pump,
        ActuatorKind.Fan => DeviceKinds.Fan,
        _ => DeviceKinds.Exhaust
    };
}

public sealed class MainManualOverrideCatalog(HydrotronicsDbContext db) : IManualOverrideCatalog
{
    public async Task<IReadOnlyList<ManualOverrideSnapshot>> ActiveAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        var rows = await db.Overrides.AsNoTracking()
            .Where(item => item.ClearedAt == null && (item.ExpiresAt == null || item.ExpiresAt > nowUtc))
            .ToListAsync(cancellationToken);
        return rows.Select(item => new ManualOverrideSnapshot(item.ActuatorId, item.ForcedOn, item.CreatedAt, item.ExpiresAt)).ToList();
    }
}

public sealed class ApiTimerRulesChangeSink(IServiceScopeFactory scopes, TimerRulesVersion version) : ITimerRulesChangeSink
{
    public async Task RulesChangedAsync(IReadOnlyList<Guid> changedRuleIds, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var grow = scope.ServiceProvider.GetRequiredService<GrowService>();
        var live = scope.ServiceProvider.GetRequiredService<Hydrotronics.Application.Notifications.ILiveNotifier>();
        var timers = await grow.TimersAsync(cancellationToken);
        await live.TimersUpdatedAsync(timers, version.Current, changedRuleIds, cancellationToken);
        await grow.EvaluateControlNowAsync(cancellationToken);
    }
}

public sealed class InProcessV2TimerControlSource(IServiceScopeFactory scopes, ILogger<InProcessV2TimerControlSource> logger) : IV2TimerControlSource
{
    public async Task<IReadOnlyList<V2TimerSignal>> EvaluateAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var rules = scope.ServiceProvider.GetRequiredService<TimerRulesService>();
            var states = await rules.EvaluateControlAsync(nowUtc, cancellationToken);
            return states.Select(state => new V2TimerSignal(
                state.ActuatorId,
                state.Owns,
                state.DesiredOn,
                state.RuleId,
                state.RuleName,
                state.Mode,
                state.RemainingSeconds)).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "v2 timer evaluation failed; legacy control continues.");
            return [];
        }
    }

    public async Task<bool> HasEnabledIntervalRulesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<TimerRulesService>().HasEnabledIntervalRulesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "v2 interval-rule lookup failed.");
            return false;
        }
    }
}

public sealed class V2TimerPulseService(
    IServiceScopeFactory scopes,
    IOptions<HydrotronicsOptions> options,
    ILogger<V2TimerPulseService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.LoopEnabled)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var grow = scope.ServiceProvider.GetRequiredService<GrowService>();
                if (!await grow.HasV2IntervalRulesAsync(stoppingToken))
                {
                    continue;
                }

                await grow.EvaluateControlNowAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "v2 timer pulse evaluation failed.");
            }
        }
    }
}
