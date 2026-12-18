using Hydrotronics.Application.Contracts;

namespace Hydrotronics.Application.Time;

public interface ISystemTimeService
{
    Task<SystemTimeReading> ReadAsync(CancellationToken cancellationToken);
    Task<SystemTimeDto> GetAsync(CancellationToken cancellationToken);
    Task<SystemTimeDto> UpdateAsync(UpdateSystemTimeRequest request, CancellationToken cancellationToken);
    Task EnsureSyncAsync(CancellationToken cancellationToken);
}

public sealed class SystemTimeReading
{
    public SystemTimeDto Time { get; init; } = new();

    /// <summary>
    /// True when <see cref="SystemTimeDto.NtpSynced"/> came from the OS helper or from an explicit manual-mode decision.
    /// Status then prefers it over the host-metrics clock flag.
    /// </summary>
    public bool ClockSyncKnown { get; init; }
}
