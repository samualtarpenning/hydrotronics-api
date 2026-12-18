using Hydrotronics.Application.Contracts;

namespace Hydrotronics.Application.Status;

public interface ISystemStatusSource
{
    Task<SystemStatusDto> BuildAsync(CancellationToken cancellationToken);
}
