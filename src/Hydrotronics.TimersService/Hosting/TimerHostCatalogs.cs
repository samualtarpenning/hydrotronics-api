using Hydrotronics.TimersService.Domain;

namespace Hydrotronics.TimersService.Hosting;

public sealed record ActuatorCatalogEntry(Guid Id, string DeviceKind);

public interface IActuatorCatalog
{
    Task<ActuatorCatalogEntry?> FindAsync(Guid id, CancellationToken cancellationToken);
    Task<Guid> ResolveByKindAsync(string deviceKind, CancellationToken cancellationToken);
}

public sealed record ManualOverrideSnapshot(
    Guid ActuatorId,
    bool ForcedOn,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ExpiresAtUtc);

public interface IManualOverrideCatalog
{
    Task<IReadOnlyList<ManualOverrideSnapshot>> ActiveAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken);
}

public interface ITimerRulesChangeSink
{
    Task RulesChangedAsync(IReadOnlyList<Guid> changedRuleIds, CancellationToken cancellationToken);
}

public sealed class SeededActuatorCatalog : IActuatorCatalog
{
    public Task<ActuatorCatalogEntry?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        try
        {
            return Task.FromResult<ActuatorCatalogEntry?>(new ActuatorCatalogEntry(id, DeviceKinds.FromActuatorId(id)));
        }
        catch (Exceptions.TimersValidationException)
        {
            return Task.FromResult<ActuatorCatalogEntry?>(null);
        }
    }

    public Task<Guid> ResolveByKindAsync(string deviceKind, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        return Task.FromResult(DeviceKinds.DefaultActuatorId(deviceKind));
    }
}

public sealed class EmptyManualOverrideCatalog : IManualOverrideCatalog
{
    public Task<IReadOnlyList<ManualOverrideSnapshot>> ActiveAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        _ = nowUtc;
        _ = cancellationToken;
        return Task.FromResult<IReadOnlyList<ManualOverrideSnapshot>>([]);
    }
}

public sealed class NullTimerRulesChangeSink : ITimerRulesChangeSink
{
    public Task RulesChangedAsync(IReadOnlyList<Guid> changedRuleIds, CancellationToken cancellationToken)
    {
        _ = changedRuleIds;
        _ = cancellationToken;
        return Task.CompletedTask;
    }
}

public sealed class TimerRulesVersion
{
    private long _version;

    public long Current => Interlocked.Read(ref _version);

    public long Bump() => Interlocked.Increment(ref _version);
}
