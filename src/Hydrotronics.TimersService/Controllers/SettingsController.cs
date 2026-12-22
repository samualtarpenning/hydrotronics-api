using System.Text.Json;
using Hydrotronics.TimersService.Contracts;
using Hydrotronics.TimersService.Services;
using Microsoft.AspNetCore.Mvc;

namespace Hydrotronics.TimersService.Controllers;

[ApiController]
[Route("api/v2/settings")]
public sealed class SettingsController(SettingsService settings) : ControllerBase
{
    [HttpGet]
    public Task<SettingsSnapshotDto> Get(CancellationToken cancellationToken) => settings.GetAsync(cancellationToken);

    [HttpPut("{section}")]
    public Task<SettingsSnapshotDto> Update(string section, [FromBody] JsonElement body, CancellationToken cancellationToken)
        => settings.UpdateAsync(section, body, cancellationToken);
}
