using Hydrotronics.TimersService.Contracts;
using Hydrotronics.TimersService.Services;
using Microsoft.AspNetCore.Mvc;

namespace Hydrotronics.TimersService.Controllers;

[ApiController]
[Route("api/v2/timers")]
public sealed class TimerRulesController(TimerRulesService rules) : ControllerBase
{
    [HttpGet("rules")]
    public Task<List<TimerRuleDto>> List([FromQuery] string? deviceKind, [FromQuery] Guid? actuatorId, CancellationToken cancellationToken)
        => rules.ListAsync(deviceKind, actuatorId, cancellationToken);

    [HttpGet("rules/{id:guid}")]
    public Task<TimerRuleDto> Get(Guid id, CancellationToken cancellationToken) => rules.GetAsync(id, cancellationToken);

    [HttpPost("rules")]
    public async Task<ActionResult<TimerRuleDto>> Create(TimerRuleWriteRequest request, CancellationToken cancellationToken)
    {
        var created = await rules.CreateAsync(request, cancellationToken);
        return Created($"/api/v2/timers/rules/{created.Id}", created);
    }

    [HttpPost("rules/batch")]
    public Task<TimerRuleBatchResultDto> Batch(TimerRuleBatchRequest request, CancellationToken cancellationToken)
        => rules.BatchAsync(request, cancellationToken);

    [HttpPut("rules/{id:guid}")]
    public Task<TimerRuleDto> Update(Guid id, TimerRuleWriteRequest request, CancellationToken cancellationToken)
        => rules.UpdateAsync(id, request, cancellationToken);

    [HttpPatch("rules/{id:guid}/enabled")]
    public Task<TimerRuleDto> SetEnabled(Guid id, TimerRuleEnabledRequest request, CancellationToken cancellationToken)
        => rules.SetEnabledAsync(id, request.Enabled, cancellationToken);

    [HttpDelete("rules/{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        await rules.DeleteAsync(id, cancellationToken);
        return NoContent();
    }

    [HttpGet("preview")]
    public Task<TimerPreviewDto> Preview([FromQuery] string? date, [FromQuery] string? deviceKind, CancellationToken cancellationToken)
        => rules.PreviewAsync(date, deviceKind, cancellationToken);

    [HttpGet("evaluate")]
    public Task<TimerEvaluateDto> Evaluate([FromQuery] DateTimeOffset? atUtc, CancellationToken cancellationToken)
        => rules.EvaluateAsync(atUtc, cancellationToken);
}
