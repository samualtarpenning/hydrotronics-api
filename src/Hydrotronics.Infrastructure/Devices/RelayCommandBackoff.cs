namespace Hydrotronics.Infrastructure.Devices;

public sealed class RelayCommandBackoff
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, Failure> _failures = [];

    public bool ShouldSkip(Guid actuatorId, bool desired, DateTimeOffset now, bool force)
    {
        if (force)
        {
            return false;
        }

        lock (_gate)
        {
            return _failures.TryGetValue(actuatorId, out var failure)
                && failure.Desired == desired
                && now - failure.At < DeviceHttpClients.CommandBackoff;
        }
    }

    public bool RecordFailure(Guid actuatorId, bool desired, DateTimeOffset now)
    {
        lock (_gate)
        {
            var first = !_failures.TryGetValue(actuatorId, out var previous) || previous.Desired != desired;
            _failures[actuatorId] = new Failure(desired, now);
            return first;
        }
    }

    public void RecordSuccess(Guid actuatorId)
    {
        lock (_gate)
        {
            _failures.Remove(actuatorId);
        }
    }

    private readonly record struct Failure(bool Desired, DateTimeOffset At);
}
