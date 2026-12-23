using Hydrotronics.Application.Control;
using Hydrotronics.Domain;

namespace Hydrotronics.Tests;

public class ControlDecisionTests
{
    private static readonly Guid ActuatorId = Guid.Parse("55555555-5555-4555-8555-555555555555");
    private static readonly Guid DeviceId = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly DateTimeOffset Now = new(2026, 6, 15, 18, 0, 0, TimeSpan.Zero);

    [Fact]
    public void OpenScheduleTurnsActuatorOn()
    {
        var decision = ControlDecisionEngine.Decide(Input(schedules: [Schedule(new TimeOnly(6, 0), new TimeOnly(22, 0))]));
        Assert.True(decision.DesiredOn);
        Assert.Equal(CommandSource.Schedule, decision.Source);
    }

    [Fact]
    public void ClosedScheduleTurnsActuatorOff()
    {
        var decision = ControlDecisionEngine.Decide(Input(localTime: new TimeOnly(23, 0), schedules: [Schedule(new TimeOnly(6, 0), new TimeOnly(22, 0))]));
        Assert.False(decision.DesiredOn);
        Assert.Equal(CommandSource.Schedule, decision.Source);
    }

    [Fact]
    public void ScheduleGatesCycle()
    {
        var decision = ControlDecisionEngine.Decide(Input(
            localTime: new TimeOnly(23, 0),
            schedules: [Schedule(new TimeOnly(6, 0), new TimeOnly(22, 0))],
            cycles: [Cycle(on: true)]));
        Assert.False(decision.DesiredOn);
        Assert.Equal(CommandSource.Schedule, decision.Source);
    }

    [Fact]
    public void OneShotBeatsClosedSchedule()
    {
        var decision = ControlDecisionEngine.Decide(Input(
            localTime: new TimeOnly(23, 0),
            schedules: [Schedule(new TimeOnly(6, 0), new TimeOnly(22, 0))],
            shots: [Shot(true, Now.AddMinutes(5), Now)]));
        Assert.True(decision.DesiredOn);
        Assert.Equal(CommandSource.OneShot, decision.Source);
    }

    [Fact]
    public void ExpiredOneShotFallsThroughAtTheBoundary()
    {
        var decision = ControlDecisionEngine.Decide(Input(
            schedules: [Schedule(new TimeOnly(6, 0), new TimeOnly(22, 0))],
            shots: [Shot(false, Now, Now.AddMinutes(-1))]));
        Assert.True(decision.DesiredOn);
        Assert.Equal(CommandSource.Schedule, decision.Source);
    }

    [Fact]
    public void UntilAutoOverrideHasNoEndAndStillWins()
    {
        var decision = ControlDecisionEngine.Decide(Input(
            schedules: [Schedule(new TimeOnly(6, 0), new TimeOnly(22, 0))],
            overrides: [new ManualOverrideSignal(Guid.NewGuid(), ActuatorId, false, null, Now, null, "until auto")]));
        Assert.False(decision.DesiredOn);
        Assert.Equal(CommandSource.ManualOverride, decision.Source);
    }

    [Fact]
    public void LaterManualOverrideBeatsEarlierOneShot()
    {
        var decision = ControlDecisionEngine.Decide(Input(
            shots: [Shot(true, Now.AddMinutes(10), Now.AddMinutes(-2))],
            overrides: [Override(false, Now.AddMinutes(10), Now)]));
        Assert.False(decision.DesiredOn);
        Assert.Equal(CommandSource.ManualOverride, decision.Source);
    }

    [Fact]
    public void TiePrefersOneShot()
    {
        var decision = ControlDecisionEngine.Decide(Input(
            shots: [Shot(true, Now.AddMinutes(10), Now)],
            overrides: [Override(false, Now.AddMinutes(10), Now)]));
        Assert.True(decision.DesiredOn);
        Assert.Equal(CommandSource.OneShot, decision.Source);
    }

    [Fact]
    public void AutomationDoesNotBeatSchedule()
    {
        var decision = ControlDecisionEngine.Decide(Input(
            schedules: [Schedule(new TimeOnly(6, 0), new TimeOnly(22, 0))],
            rules: [Rule(true, 70, 80)]));
        Assert.True(decision.DesiredOn);
        Assert.Equal(CommandSource.Schedule, decision.Source);
    }

    [Fact]
    public void UnhealthySensorFailsSafeWhenAutomationOwnsTheActuator()
    {
        var decision = ControlDecisionEngine.Decide(Input(rules: [Rule(true, 70, 80, healthy: false)]));
        Assert.False(decision.DesiredOn);
        Assert.Equal(CommandSource.FailSafe, decision.Source);
    }

    [Fact]
    public void DisabledRuleDoesNotFailSafe()
    {
        var decision = ControlDecisionEngine.Decide(Input(rules: [Rule(true, 70, 80, enabled: false, healthy: false)]));
        Assert.Null(decision.DesiredOn);
        Assert.Equal(CommandSource.None, decision.Source);
    }

    [Fact]
    public void V2TimerBeatsScheduleAndLosesToOverride()
    {
        var v2Off = new V2TimerSignal(ActuatorId, true, false, Guid.NewGuid(), "Night off", "Window", null);
        var scheduled = ControlDecisionEngine.Decide(Input(
            schedules: [Schedule(new TimeOnly(6, 0), new TimeOnly(22, 0))],
            v2Timers: [v2Off]));
        Assert.False(scheduled.DesiredOn);
        Assert.Equal(CommandSource.TimerRule, scheduled.Source);

        var overridden = ControlDecisionEngine.Decide(Input(
            schedules: [Schedule(new TimeOnly(6, 0), new TimeOnly(22, 0))],
            overrides: [Override(true, Now.AddMinutes(10), Now)],
            v2Timers: [v2Off]));
        Assert.True(overridden.DesiredOn);
        Assert.Equal(CommandSource.ManualOverride, overridden.Source);
    }

    [Fact]
    public void V2IntervalPulseFollowsDesiredOn()
    {
        var on = ControlDecisionEngine.Decide(Input(v2Timers: [new V2TimerSignal(ActuatorId, true, true, Guid.NewGuid(), "Pulse", "Interval", 1)]));
        Assert.True(on.DesiredOn);
        Assert.Equal(CommandSource.TimerRule, on.Source);

        var off = ControlDecisionEngine.Decide(Input(v2Timers: [new V2TimerSignal(ActuatorId, true, false, Guid.NewGuid(), "Pulse", "Interval", 1)]));
        Assert.False(off.DesiredOn);
        Assert.Equal(CommandSource.TimerRule, off.Source);
    }

    [Fact]
    public void RelayOfflineBeatsSchedule()
    {
        var decision = ControlDecisionEngine.Decide(Input(relayOnline: false, schedules: [Schedule(new TimeOnly(6, 0), new TimeOnly(22, 0))]));
        Assert.False(decision.DesiredOn);
        Assert.Equal(CommandSource.Interlock, decision.Source);
    }

    [Fact]
    public void MissingSensorDoesNotTripMetricInterlock()
    {
        var decision = ControlDecisionEngine.Decide(Input(
            shots: [Shot(true, Now.AddMinutes(5), Now)],
            interlocks: [MetricInterlock(installed: false, healthy: false, value: null)]));
        Assert.True(decision.DesiredOn);
        Assert.Equal(CommandSource.OneShot, decision.Source);
    }

    [Fact]
    public void InstalledLowReservoirBeatsOneShot()
    {
        var decision = ControlDecisionEngine.Decide(Input(
            shots: [Shot(true, Now.AddMinutes(5), Now)],
            interlocks: [MetricInterlock(installed: true, healthy: true, value: 10)]));
        Assert.False(decision.DesiredOn);
        Assert.Equal(CommandSource.Interlock, decision.Source);
    }

    [Fact]
    public void MaxRunLatchesOffUntilDemandClears()
    {
        var on = ControlDecisionEngine.Decide(Input(
            isOn: true,
            turnedOn: Now.AddSeconds(-1000),
            maxRun: 900,
            schedules: [Schedule(new TimeOnly(6, 0), new TimeOnly(22, 0))]));
        Assert.False(on.DesiredOn);
        Assert.True(on.LatchMaxRun);

        var held = ControlDecisionEngine.Decide(Input(
            isOn: false,
            latched: true,
            schedules: [Schedule(new TimeOnly(6, 0), new TimeOnly(22, 0))]));
        Assert.False(held.DesiredOn);
        Assert.True(held.LatchMaxRun);

        var cleared = ControlDecisionEngine.Decide(Input(
            isOn: false,
            latched: true,
            localTime: new TimeOnly(23, 0),
            schedules: [Schedule(new TimeOnly(6, 0), new TimeOnly(22, 0))]));
        Assert.False(cleared.DesiredOn);
        Assert.True(cleared.ClearMaxRunLatch);
    }

    private static ActuatorControlInput Input(
        bool relayOnline = true,
        TimeOnly? localTime = null,
        bool isOn = false,
        DateTimeOffset? turnedOn = null,
        int? maxRun = null,
        bool latched = false,
        bool isDay = true,
        IReadOnlyList<ScheduleSignal>? schedules = null,
        IReadOnlyList<CycleSignal>? cycles = null,
        IReadOnlyList<OneShotSignal>? shots = null,
        IReadOnlyList<ManualOverrideSignal>? overrides = null,
        IReadOnlyList<RuleSignal>? rules = null,
        IReadOnlyList<InterlockSignal>? interlocks = null,
        IReadOnlyList<V2TimerSignal>? v2Timers = null)
    {
        var time = localTime ?? new TimeOnly(13, 0);
        return new ActuatorControlInput(
            new ActuatorSignal(ActuatorId, ActuatorKind.Pump, DeviceId, isOn, turnedOn, maxRun, latched),
            relayOnline,
            new LocalClock(new DateOnly(2026, 6, 15), time, DayOfWeek.Monday),
            Now,
            isDay,
            schedules ?? [],
            cycles ?? [],
            shots ?? [],
            overrides ?? [],
            rules ?? [],
            interlocks ?? [],
            v2Timers);
    }

    private static ScheduleSignal Schedule(TimeOnly start, TimeOnly end)
        => new(Guid.NewGuid(), ActuatorId, true, Weekday.All, start, end, true);

    private static CycleSignal Cycle(bool on)
        => new(Guid.NewGuid(), ActuatorId, true, on ? 3600 : 1, on ? 1 : 3600, null, null, Weekday.All, Now.AddHours(-1));

    private static OneShotSignal Shot(bool on, DateTimeOffset ends, DateTimeOffset created)
        => new(Guid.NewGuid(), ActuatorId, on, ends, created, null, "test");

    private static ManualOverrideSignal Override(bool on, DateTimeOffset ends, DateTimeOffset created)
        => new(Guid.NewGuid(), ActuatorId, on, ends, created, null, "test");

    private static RuleSignal Rule(bool desiredOn, double value, double threshold, bool enabled = true, bool healthy = true)
        => new(Guid.NewGuid(), ActuatorId, enabled, DayPhase.Any, SensorMetric.Humidity, ComparisonOperator.GreaterThan, threshold, desiredOn, true, healthy, value);

    private static InterlockSignal MetricInterlock(bool installed, bool healthy, double? value)
        => new(Guid.NewGuid(), "Reservoir low blocks pump", true, 80, InterlockKind.MetricThreshold, null, true, ActuatorId, ActuatorKind.Pump, SensorMetric.ReservoirLevel, ComparisonOperator.LessThan, 20, installed, healthy, value, null);
}
