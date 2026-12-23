using Hydrotronics.Application.Contracts;
using Hydrotronics.Application.Updates;

namespace Hydrotronics.Application.Notifications;

public interface ILiveNotifier
{
    Task ReadingsAsync(IReadOnlyList<ReadingDto> readings, CancellationToken cancellationToken);
    Task ActuatorAsync(ActuatorDto actuator, CancellationToken cancellationToken);
    Task DeviceAsync(DeviceDto device, CancellationToken cancellationToken);
    Task AlertAsync(AlertDto alert, CancellationToken cancellationToken);
    Task TimersAsync(IReadOnlyList<TimerDto> timers, CancellationToken cancellationToken);
    Task TimersUpdatedAsync(IReadOnlyList<TimerDto> timers, long rulesVersion, IReadOnlyList<Guid> changedRuleIds, CancellationToken cancellationToken)
        => TimersAsync(timers, cancellationToken);
    Task SystemStatusAsync(SystemStatusDto status, CancellationToken cancellationToken);
    Task TimeAsync(SystemTimeDto time, CancellationToken cancellationToken);
    Task LatchesAsync(IReadOnlyList<SafetyLatchDto> latches, CancellationToken cancellationToken);
    Task RestartAsync(RestartEventDto restart, CancellationToken cancellationToken);
    Task CameraStillAsync(CameraStillDto still, CancellationToken cancellationToken);
    Task UpdateProgressAsync(UpdateProgressEventDto progress, CancellationToken cancellationToken) => Task.CompletedTask;
    Task UpdateJobCompletedAsync(UpdateJobCompletedEventDto completed, CancellationToken cancellationToken) => Task.CompletedTask;
    Task UpdatesAvailableAsync(UpdatesAvailableEventDto available, CancellationToken cancellationToken) => Task.CompletedTask;
}

public sealed class NullLiveNotifier : ILiveNotifier
{
    public Task ReadingsAsync(IReadOnlyList<ReadingDto> readings, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task ActuatorAsync(ActuatorDto actuator, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task DeviceAsync(DeviceDto device, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task AlertAsync(AlertDto alert, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task TimersAsync(IReadOnlyList<TimerDto> timers, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task SystemStatusAsync(SystemStatusDto status, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task TimeAsync(SystemTimeDto time, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task LatchesAsync(IReadOnlyList<SafetyLatchDto> latches, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task RestartAsync(RestartEventDto restart, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task CameraStillAsync(CameraStillDto still, CancellationToken cancellationToken) => Task.CompletedTask;
}
