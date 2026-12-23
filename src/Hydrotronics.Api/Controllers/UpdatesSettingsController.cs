using Hydrotronics.Application.Updates;
using Hydrotronics.Infrastructure.Updates;
using Microsoft.AspNetCore.Mvc;

namespace Hydrotronics.Api.Controllers;

[ApiController]
[Route("api/v2/settings")]
public sealed class UpdatesSettingsController(UpdateCoordinator updates) : ControllerBase
{
    [HttpPut("updates")]
    public Task<UpdateSettingsDto> Put([FromBody] UpdateSettingsDto body, CancellationToken cancellationToken)
        => updates.PutSettingsAsync(body, cancellationToken);
}
