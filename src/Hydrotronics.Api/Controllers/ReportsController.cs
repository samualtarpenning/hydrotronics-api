using Hydrotronics.Application.Contracts;
using Hydrotronics.Infrastructure.Services;
using Microsoft.AspNetCore.Mvc;

namespace Hydrotronics.Api.Controllers;

[ApiController]
public sealed class ReportsController(ReportsService reports) : ControllerBase
{
    [HttpGet("/api/capabilities")]
    public Task<CapabilitiesDto> Capabilities(CancellationToken cancellationToken)
        => reports.CapabilitiesAsync(cancellationToken);

    [HttpGet("/api/actuators/commands")]
    public Task<ReportPageDto<ActuatorCommandReportDto>> Commands(
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] string? actuator,
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        CancellationToken cancellationToken)
        => reports.CommandsAsync(from, to, actuator, page, pageSize, cancellationToken);

    [HttpGet("/api/v2/timers/rules/history")]
    public Task<ReportPageDto<RuleHistoryDto>> RuleHistory(
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] Guid? ruleId,
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        CancellationToken cancellationToken)
        => reports.RuleHistoryAsync(from, to, ruleId, page, pageSize, cancellationToken);

    [HttpGet("/api/devices/rssi-history")]
    public Task<ReportPageDto<RssiHistoryDto>> RssiHistory(
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] Guid? deviceId,
        [FromQuery] string? resolution,
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        CancellationToken cancellationToken)
        => reports.RssiHistoryAsync(from, to, deviceId, resolution, page, pageSize, cancellationToken);

    [HttpGet("/api/settings/relay-wattage")]
    public Task<RelayWattageDto> GetWattage(CancellationToken cancellationToken)
        => reports.GetWattageAsync(cancellationToken);

    [HttpPut("/api/settings/relay-wattage")]
    public Task<RelayWattageDto> PutWattage(RelayWattageDto request, CancellationToken cancellationToken)
        => reports.PutWattageAsync(request, cancellationToken);
}
