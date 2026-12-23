using Hydrotronics.Application.Contracts;
using Hydrotronics.Application.Notifications;
using Hydrotronics.Application.Updates;
using Microsoft.Extensions.Logging;

namespace Hydrotronics.Infrastructure.Notifications;

/// <summary>
/// A dropped client or a transient send failure must not escape into the poll loop.
/// The next tick broadcasts again.
/// </summary>
public sealed class GuardingLiveNotifier(ILiveNotifier inner, ILogger logger) : ILiveNotifier
{
    public Task ReadingsAsync(IReadOnlyList<ReadingDto> readings, CancellationToken cancellationToken)
        => Guard(() => inner.ReadingsAsync(readings, cancellationToken), "ReadingsReceived", cancellationToken);

    public Task ActuatorAsync(ActuatorDto actuator, CancellationToken cancellationToken)
        => Guard(() => inner.ActuatorAsync(actuator, cancellationToken), "ActuatorStateChanged", cancellationToken);

    public Task DeviceAsync(DeviceDto device, CancellationToken cancellationToken)
        => Guard(() => inner.DeviceAsync(device, cancellationToken), "DeviceStatusChanged", cancellationToken);

    public Task AlertAsync(AlertDto alert, CancellationToken cancellationToken)
        => Guard(() => inner.AlertAsync(alert, cancellationToken), "AlertRaised", cancellationToken);

    public Task TimersAsync(IReadOnlyList<TimerDto> timers, CancellationToken cancellationToken)
        => Guard(() => inner.TimersAsync(timers, cancellationToken), "TimersUpdated", cancellationToken);

    public Task TimersUpdatedAsync(IReadOnlyList<TimerDto> timers, long rulesVersion, IReadOnlyList<Guid> changedRuleIds, CancellationToken cancellationToken)
        => Guard(() => inner.TimersUpdatedAsync(timers, rulesVersion, changedRuleIds, cancellationToken), "TimersUpdated", cancellationToken);

    public Task SystemStatusAsync(SystemStatusDto status, CancellationToken cancellationToken)
        => Guard(() => inner.SystemStatusAsync(status, cancellationToken), "SystemStatusUpdated", cancellationToken);

    public Task TimeAsync(SystemTimeDto time, CancellationToken cancellationToken)
        => Guard(() => inner.TimeAsync(time, cancellationToken), "TimeUpdated", cancellationToken);

    public Task LatchesAsync(IReadOnlyList<SafetyLatchDto> latches, CancellationToken cancellationToken)
        => Guard(() => inner.LatchesAsync(latches, cancellationToken), "LatchesUpdated", cancellationToken);

    public Task RestartAsync(RestartEventDto restart, CancellationToken cancellationToken)
        => Guard(() => inner.RestartAsync(restart, cancellationToken), "RestartRecorded", cancellationToken);

    public Task CameraStillAsync(CameraStillDto still, CancellationToken cancellationToken)
        => Guard(() => inner.CameraStillAsync(still, cancellationToken), "CameraStillCaptured", cancellationToken);

    public Task UpdateProgressAsync(UpdateProgressEventDto progress, CancellationToken cancellationToken)
        => Guard(() => inner.UpdateProgressAsync(progress, cancellationToken), "UpdateProgress", cancellationToken);

    public Task UpdateJobCompletedAsync(UpdateJobCompletedEventDto completed, CancellationToken cancellationToken)
        => Guard(() => inner.UpdateJobCompletedAsync(completed, cancellationToken), "UpdateJobCompleted", cancellationToken);

    public Task UpdatesAvailableAsync(UpdatesAvailableEventDto available, CancellationToken cancellationToken)
        => Guard(() => inner.UpdatesAvailableAsync(available, cancellationToken), "UpdatesAvailable", cancellationToken);

    private async Task Guard(Func<Task> send, string name, CancellationToken cancellationToken)
    {
        try
        {
            await send();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Live event {Event} was not delivered. Polling and later broadcasts continue.", name);
        }
    }
}
