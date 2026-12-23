using Hydrotronics.Application.Updates;
using Hydrotronics.Infrastructure.Updates;
using Microsoft.AspNetCore.Mvc;

namespace Hydrotronics.Api.Controllers;

[ApiController]
[Route("api/v2/updates")]
public sealed class UpdatesController(UpdateCoordinator updates) : ControllerBase
{
    [HttpGet]
    public Task<UpdateInventoryDto> Inventory(CancellationToken cancellationToken)
        => updates.GetInventoryAsync(ClientVersion(), ClientId(), cancellationToken);

    [HttpPost("check")]
    public async Task<IActionResult> Check([FromBody] UpdateCheckRequest? request, CancellationToken cancellationToken)
    {
        var result = await updates.CheckAsync(request?.Targets, ClientVersion(), ClientId(), auto: false, cancellationToken);
        return result is UpdateCheckAcceptedDto accepted
            ? Accepted(accepted)
            : Ok(result);
    }

    [HttpPost("install")]
    public async Task<IActionResult> Install([FromBody] UpdateInstallRequest request, CancellationToken cancellationToken)
    {
        var accepted = await updates.InstallAsync(request, "manual", cancellationToken);
        return Accepted(accepted);
    }

    [HttpGet("jobs/{id}")]
    public Task<UpdateJobDto> Job(string id, CancellationToken cancellationToken)
        => updates.GetJobAsync(id, cancellationToken);

    [HttpGet("jobs")]
    public Task<UpdateJobListDto> Jobs([FromQuery] int? limit, CancellationToken cancellationToken)
        => updates.ListJobsAsync(limit, cancellationToken);

    [HttpPost("jobs/{id}/targets/{target}/retry")]
    public async Task<IActionResult> Retry(string id, string target, [FromQuery] bool force, CancellationToken cancellationToken)
    {
        var accepted = await updates.RetryAsync(id, target, force, cancellationToken);
        return Accepted(accepted);
    }

    [HttpPost("jobs/{id}/cancel")]
    public async Task<IActionResult> Cancel(string id, CancellationToken cancellationToken)
    {
        var accepted = await updates.CancelAsync(id, cancellationToken);
        return Accepted(accepted);
    }

    private string? ClientVersion()
    {
        var value = Request.Headers["X-Client-Version"].ToString();
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private string? ClientId()
    {
        var value = Request.Headers["X-Client-Id"].ToString();
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
