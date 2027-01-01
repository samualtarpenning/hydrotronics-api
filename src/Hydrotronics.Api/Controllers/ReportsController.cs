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

    [HttpGet("/api/stages/history")]
    public Task<ReportPageDto<StageHistoryDto>> StageHistory(
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        CancellationToken cancellationToken)
        => reports.StageHistoryAsync(from, to, page, pageSize, cancellationToken);

    [HttpPost("/api/stages")]
    public Task<StageHistoryDto> OpenStage(StageHistoryWriteRequest request, CancellationToken cancellationToken)
        => reports.OpenStageAsync(request, cancellationToken);

    [HttpGet("/api/dosing/records")]
    public Task<ReportPageDto<DosingRecordDto>> DosingRecords(
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] string? kind,
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        CancellationToken cancellationToken)
        => reports.DosingRecordsAsync(from, to, kind, page, pageSize, cancellationToken);

    [HttpPost("/api/dosing/records")]
    public Task<DosingRecordDto> AddDosingRecord(DosingRecordWriteRequest request, CancellationToken cancellationToken)
        => reports.AddDosingRecordAsync(request, cancellationToken);

    [HttpGet("/api/harvests")]
    public Task<ReportPageDto<HarvestDto>> Harvests(
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        CancellationToken cancellationToken)
        => reports.HarvestsAsync(from, to, page, pageSize, cancellationToken);

    [HttpPost("/api/harvests")]
    public Task<HarvestDto> AddHarvest(HarvestWriteRequest request, CancellationToken cancellationToken)
        => reports.AddHarvestAsync(request, cancellationToken);

    [HttpPut("/api/harvests/{id:long}")]
    public Task<HarvestDto> UpdateHarvest(long id, HarvestWriteRequest request, CancellationToken cancellationToken)
        => reports.UpdateHarvestAsync(id, request, cancellationToken);

    [HttpDelete("/api/harvests/{id:long}")]
    public async Task<IActionResult> DeleteHarvest(long id, CancellationToken cancellationToken)
    {
        await reports.DeleteHarvestAsync(id, cancellationToken);
        return NoContent();
    }
}
