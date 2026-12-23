using Hydrotronics.Domain;

namespace Hydrotronics.Application.Control;

public sealed record LocalClock(DateOnly Date, TimeOnly Time, DayOfWeek Day);

public sealed record ActuatorSignal(
    Guid Id,
    ActuatorKind Kind,
    Guid DeviceId,
    bool IsOn,
    DateTimeOffset? TurnedOnAt,
    int? MaxRunSeconds,
    bool MaxRunLatched);

public sealed record ScheduleSignal(
    Guid Id,
    Guid ActuatorId,
    bool Enabled,
    Weekday Days,
    TimeOnly StartLocal,
    TimeOnly EndLocal,
    bool DesiredOn);

public sealed record CycleSignal(
    Guid Id,
    Guid ActuatorId,
    bool Enabled,
    int OnSeconds,
    int OffSeconds,
    TimeOnly? WindowStart,
    TimeOnly? WindowEnd,
    Weekday Days,
    DateTimeOffset AnchorUtc);

public sealed record OneShotSignal(
    Guid Id,
    Guid ActuatorId,
    bool DesiredOn,
    DateTimeOffset EndsAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CancelledAt,
    string? Reason);

public sealed record ManualOverrideSignal(
    Guid Id,
    Guid ActuatorId,
    bool ForcedOn,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ClearedAt,
    string? Reason);

public sealed record RuleSignal(
    Guid Id,
    Guid TargetActuatorId,
    bool Enabled,
    DayPhase Phase,
    SensorMetric Metric,
    ComparisonOperator Operator,
    double Threshold,
    bool DesiredOn,
    bool SensorInstalled,
    bool SourceHealthy,
    double? Value);

public sealed record InterlockSignal(
    Guid Id,
    string Name,
    bool Enabled,
    int Priority,
    InterlockKind Kind,
    Guid? DeviceId,
    bool DeviceOnline,
    Guid? TargetActuatorId,
    ActuatorKind? TargetActuatorKind,
    SensorMetric? Metric,
    ComparisonOperator? Operator,
    double? Threshold,
    bool SensorInstalled,
    bool SourceHealthy,
    double? MetricValue,
    int? MaxRunSeconds);

public sealed record V2TimerSignal(
    Guid ActuatorId,
    bool Owns,
    bool DesiredOn,
    Guid? RuleId,
    string? RuleName,
    string? Mode,
    int? RemainingSeconds);

public interface IV2TimerControlSource
{
    Task<IReadOnlyList<V2TimerSignal>> EvaluateAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken);
    Task<bool> HasEnabledIntervalRulesAsync(CancellationToken cancellationToken);
}

public sealed class NullV2TimerControlSource : IV2TimerControlSource
{
    public Task<IReadOnlyList<V2TimerSignal>> EvaluateAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        _ = nowUtc;
        _ = cancellationToken;
        return Task.FromResult<IReadOnlyList<V2TimerSignal>>([]);
    }

    public Task<bool> HasEnabledIntervalRulesAsync(CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        return Task.FromResult(false);
    }
}

public sealed record ActuatorControlInput(
    ActuatorSignal Actuator,
    bool RelayDeviceOnline,
    LocalClock NowLocal,
    DateTimeOffset NowUtc,
    bool IsDay,
    IReadOnlyList<ScheduleSignal> Schedules,
    IReadOnlyList<CycleSignal> Cycles,
    IReadOnlyList<OneShotSignal> OneShots,
    IReadOnlyList<ManualOverrideSignal> Overrides,
    IReadOnlyList<RuleSignal> Rules,
    IReadOnlyList<InterlockSignal> Interlocks,
    IReadOnlyList<V2TimerSignal>? V2Timers = null);

public sealed record ActuatorDecision(
    Guid ActuatorId,
    bool? DesiredOn,
    CommandSource Source,
    string Reason,
    bool LatchMaxRun = false,
    bool ClearMaxRunLatch = false);
