using Hydrotronics.Application.Contracts;
using Hydrotronics.Application.Stages;
using Hydrotronics.Application.Devices;
using Hydrotronics.Application.Exceptions;
using Hydrotronics.Application.Notifications;
using Hydrotronics.Application.Time;
using Hydrotronics.Infrastructure.Devices;
using Hydrotronics.Infrastructure.Hosting;
using Hydrotronics.Infrastructure.Options;
using Hydrotronics.Infrastructure.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Hydrotronics.Api.Controllers;

[ApiController]
[Route("api")]
public sealed class DashboardController(GrowService grow) : ControllerBase
{
    [HttpGet("dashboard")]
    public Task<DashboardDto> Dashboard(CancellationToken cancellationToken) => grow.DashboardAsync(cancellationToken);

    [HttpGet("readings/current")]
    public Task<List<ReadingDto>> Current(CancellationToken cancellationToken) => grow.CurrentAsync(cancellationToken);

    [HttpGet("history")]
    public Task<HistoryDto> History([FromQuery] string? metric, [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, [FromQuery] string? bucket, [FromQuery] Guid? deviceId, [FromQuery] string? range, [FromQuery] string? day, CancellationToken cancellationToken)
        => grow.HistoryAsync(metric, from, to, bucket, deviceId, range, day, cancellationToken);

    [HttpGet("history/export.csv")]
    [Produces("text/csv")]
    public async Task<IActionResult> Export([FromQuery] string? metric, [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, [FromQuery] string? bucket, [FromQuery] Guid? deviceId, [FromQuery] string? range, [FromQuery] string? day, CancellationToken cancellationToken)
    {
        var csv = await grow.HistoryCsvAsync(metric, from, to, bucket, deviceId, range, day, cancellationToken);
        return File(System.Text.Encoding.UTF8.GetBytes(csv), "text/csv", "history.csv");
    }

    [HttpGet("metrics")]
    public Task<List<MetricInventoryDto>> Metrics(CancellationToken cancellationToken) => grow.MetricsAsync(cancellationToken);
}

[ApiController]
[Route("api/devices")]
public sealed class DevicesController(GrowService grow, DiscoveryInbox discovery) : ControllerBase
{
    [HttpGet]
    public Task<List<DeviceDto>> List(CancellationToken cancellationToken) => grow.DevicesAsync(cancellationToken);

    [HttpGet("{id:guid}")]
    public Task<DeviceDto> Get(Guid id, CancellationToken cancellationToken) => grow.DeviceAsync(id, cancellationToken);

    [HttpPost]
    public Task<CreatedDeviceDto> Create(CreateDeviceRequest request, CancellationToken cancellationToken) => grow.CreateDeviceAsync(request, cancellationToken);

    [HttpPut("{id:guid}")]
    public Task<DeviceDto> Update(Guid id, UpdateDeviceRequest request, CancellationToken cancellationToken) => grow.UpdateDeviceAsync(id, request, cancellationToken);

    [HttpGet("{id:guid}/health")]
    public Task<DeviceHealthDto> Health(Guid id, CancellationToken cancellationToken) => grow.HealthAsync(id, cancellationToken);

    [HttpPost("{id:guid}/heartbeat")]
    public Task<DeviceHealthDto> Heartbeat(Guid id, HeartbeatPayload payload, CancellationToken cancellationToken) => grow.HeartbeatAsync(id, payload, cancellationToken);

    [HttpPost("{id:guid}/readings")]
    public async Task<IActionResult> Readings(Guid id, SensorPayload payload, CancellationToken cancellationToken)
    {
        await grow.PushReadingsAsync(id, payload.Readings, cancellationToken);
        return NoContent();
    }

    [HttpGet("discovery")]
    public DiscoveryDto Discovery() => grow.Discovery(discovery);

    [HttpPost("discover")]
    public DiscoveryDto Discover()
    {
        grow.Discover(discovery);
        return grow.Discovery(discovery);
    }
}

[ApiController]
[Route("api/actuators")]
public sealed class ActuatorsController(GrowService grow) : ControllerBase
{
    [HttpGet("/api/actuators")]
    public Task<List<ActuatorDto>> List(CancellationToken cancellationToken) => grow.ActuatorsAsync(cancellationToken);

    [HttpPost("{id:guid}/commands")]
    public Task<TimerDto> Command(Guid id, CommandRequest request, CancellationToken cancellationToken) => grow.CommandAsync(id, request, cancellationToken);

    [HttpPost("{id:guid}/override")]
    public Task<TimerDto> Override(Guid id, CommandRequest request, CancellationToken cancellationToken) => grow.OverrideAsync(id, request, cancellationToken);

    [HttpDelete("{id:guid}/override")]
    public async Task<IActionResult> ClearOverride(Guid id, CancellationToken cancellationToken)
    {
        await grow.ClearOverrideAsync(id, cancellationToken);
        return NoContent();
    }

    [HttpPost("{id:guid}/timer/extend")]
    public Task<TimerDto> Extend(Guid id, ExtendTimerRequest request, CancellationToken cancellationToken) => grow.ExtendAsync(id, request.AdditionalSeconds, cancellationToken);

    [HttpDelete("{id:guid}/timer")]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken cancellationToken)
    {
        await grow.CancelTimerAsync(id, cancellationToken);
        return NoContent();
    }

    [HttpGet("{id:guid}/history")]
    public Task<List<ActuatorRunDto>> History(Guid id, [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, CancellationToken cancellationToken)
        => grow.ActuatorHistoryAsync(id, from, to, cancellationToken);
}

[ApiController]
[Route("api/timers")]
public sealed class TimersController(GrowService grow) : ControllerBase
{
    [HttpGet]
    public Task<List<TimerDto>> List(CancellationToken cancellationToken) => grow.TimersAsync(cancellationToken);
}

[ApiController]
[Route("api/schedules")]
public sealed class SchedulesController(GrowService grow) : ControllerBase
{
    [HttpGet]
    public Task<List<ScheduleDto>> List(CancellationToken cancellationToken) => grow.SchedulesAsync(cancellationToken);

    [HttpPost]
    public Task<ScheduleDto> Create(ScheduleWriteRequest request, CancellationToken cancellationToken) => grow.CreateScheduleAsync(request, cancellationToken);

    [HttpPut("{id:guid}")]
    public Task<ScheduleDto> Update(Guid id, ScheduleWriteRequest request, CancellationToken cancellationToken) => grow.UpdateScheduleAsync(id, request, cancellationToken);

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        await grow.DeleteScheduleAsync(id, cancellationToken);
        return NoContent();
    }
}

[ApiController]
[Route("api/cycles")]
public sealed class CyclesController(GrowService grow) : ControllerBase
{
    [HttpGet]
    public Task<List<CycleDto>> List(CancellationToken cancellationToken) => grow.CyclesAsync(cancellationToken);

    [HttpPost]
    public Task<CycleDto> Create(CycleWriteRequest request, CancellationToken cancellationToken) => grow.CreateCycleAsync(request, cancellationToken);

    [HttpPut("{id:guid}")]
    public Task<CycleDto> Update(Guid id, CycleWriteRequest request, CancellationToken cancellationToken) => grow.UpdateCycleAsync(id, request, cancellationToken);

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        await grow.DeleteCycleAsync(id, cancellationToken);
        return NoContent();
    }
}

[ApiController]
[Route("api/automation-rules")]
public sealed class RulesController(GrowService grow) : ControllerBase
{
    [HttpGet]
    public Task<List<RuleDto>> List(CancellationToken cancellationToken) => grow.RulesAsync(cancellationToken);

    [HttpPost]
    public Task<RuleDto> Create(RuleWriteRequest request, CancellationToken cancellationToken) => grow.CreateRuleAsync(request, cancellationToken);

    [HttpPut("{id:guid}")]
    public Task<RuleDto> Update(Guid id, RuleWriteRequest request, CancellationToken cancellationToken) => grow.UpdateRuleAsync(id, request, cancellationToken);

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        await grow.DeleteRuleAsync(id, cancellationToken);
        return NoContent();
    }
}

[ApiController]
[Route("api/interlocks")]
public sealed class InterlocksController(GrowService grow) : ControllerBase
{
    [HttpGet]
    public Task<List<InterlockDto>> List(CancellationToken cancellationToken) => grow.InterlocksAsync(cancellationToken);

    [HttpPost]
    public Task<InterlockDto> Create(InterlockWriteRequest request, CancellationToken cancellationToken) => grow.CreateInterlockAsync(request, cancellationToken);

    [HttpPut("{id:guid}")]
    public Task<InterlockDto> Update(Guid id, InterlockWriteRequest request, CancellationToken cancellationToken) => grow.UpdateInterlockAsync(id, request, cancellationToken);

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        await grow.DeleteInterlockAsync(id, cancellationToken);
        return NoContent();
    }
}

[ApiController]
[Route("api/stages")]
public sealed class StagesController(GrowService grow) : ControllerBase
{
    [HttpGet]
    public Task<List<StageSummaryDto>> List(CancellationToken cancellationToken) => grow.StagesAsync(cancellationToken);

    [HttpGet("active")]
    public Task<ActiveStageDto> Active(CancellationToken cancellationToken) => grow.ActiveStageAsync(cancellationToken);

    [HttpPut("active")]
    public Task<ActiveStageDto> SetActive(SetActiveStageRequest request, CancellationToken cancellationToken) => grow.SetActiveStageAsync(request, cancellationToken);

    [HttpGet("{key}")]
    public Task<StageDetailDto> Get(string key, CancellationToken cancellationToken) => grow.StageAsync(key, cancellationToken);

    [HttpPut("{key}/setpoints")]
    public Task<StageDetailDto> Save(string key, SaveSetpointsRequest request, CancellationToken cancellationToken) => grow.SaveSetpointsAsync(key, request, cancellationToken);

    [HttpPost("{key}/restore-defaults")]
    public Task<StageDetailDto> Restore(string key, CancellationToken cancellationToken) => grow.RestoreDefaultsAsync(key, cancellationToken);
}

[ApiController]
[Route("api/profile")]
public sealed class ProfileController(GrowService grow) : ControllerBase
{
    [HttpGet]
    public Task<StageDetailDto> Get(CancellationToken cancellationToken) => grow.StageAsync(FixedTargets.StageKey, cancellationToken);

    [HttpPut("setpoints")]
    public Task<StageDetailDto> Save(SaveSetpointsRequest request, CancellationToken cancellationToken) => grow.SaveSetpointsAsync(FixedTargets.StageKey, request, cancellationToken);

    [HttpPost("restore-defaults")]
    public Task<StageDetailDto> Restore(CancellationToken cancellationToken) => grow.RestoreDefaultsAsync(FixedTargets.StageKey, cancellationToken);
}

[ApiController]
[Route("api/calibration-wizard")]
public sealed class CalibrationWizardController(GrowService grow) : ControllerBase
{
    [HttpGet]
    public PhWizardDto Get() => grow.CalibrationWizard();

    [HttpPost("session")]
    public Task<CalibrationSessionDto> Start([FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] CalibrationSessionStartRequest? request, CancellationToken cancellationToken)
        => grow.StartCalibrationSessionAsync(request?.PerformedBy, cancellationToken);

    [HttpGet("session")]
    public Task<CalibrationSessionDto> Current(CancellationToken cancellationToken) => grow.CalibrationSessionAsync(cancellationToken);

    [HttpPost("session/advance")]
    public Task<CalibrationSessionDto> Advance(CancellationToken cancellationToken) => grow.AdvanceCalibrationSessionAsync(cancellationToken);

    [HttpPost("session/skip")]
    public Task<CalibrationSessionDto> Skip(CancellationToken cancellationToken) => grow.SkipCalibrationSessionAsync(cancellationToken);

    [HttpPost("session/cancel")]
    public Task<CalibrationSessionDto> Cancel(CancellationToken cancellationToken) => grow.CancelCalibrationSessionAsync(cancellationToken);

    [HttpPost("session/finish")]
    public Task<CalibrationSessionDto> Finish(CancellationToken cancellationToken) => grow.FinishCalibrationSessionAsync(cancellationToken);
}

[ApiController]
[Route("api/alerts")]
public sealed class AlertsController(GrowService grow) : ControllerBase
{
    [HttpGet]
    public async Task<List<AlertDto>> List([FromQuery] bool activeOnly = true, [FromQuery] string? status = null, [FromQuery] string? category = null, [FromQuery] string? severity = null, [FromQuery] string? sort = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 200, CancellationToken cancellationToken = default)
    {
        var size = Math.Clamp(pageSize <= 0 ? 200 : pageSize, 1, 200);
        var result = await grow.AlertsAsync(activeOnly, status, category, severity, sort, page, size, cancellationToken);
        Response.Headers["X-Total-Count"] = result.Total.ToString();
        Response.Headers["X-Page"] = Math.Max(1, page).ToString();
        Response.Headers["X-Page-Size"] = size.ToString();
        return result.Items;
    }

    [HttpPost("acknowledge-all")]
    public Task<AcknowledgeAllDto> AcknowledgeAll(CancellationToken cancellationToken) => grow.AcknowledgeAllAsync(cancellationToken);

    [HttpPost("{id:long}/acknowledge")]
    public Task<AlertDto> Acknowledge(long id, CancellationToken cancellationToken) => grow.AcknowledgeAsync(id, cancellationToken);

    [HttpPut("{id:long}/note")]
    public Task<AlertDto> Note(long id, AlertNoteRequest request, CancellationToken cancellationToken) => grow.NoteAsync(id, request, cancellationToken);
}

[ApiController]
[Route("api/safety/latches")]
public sealed class SafetyLatchesController(GrowService grow) : ControllerBase
{
    [HttpGet]
    public Task<List<SafetyLatchDto>> List(CancellationToken cancellationToken) => grow.LatchesAsync(cancellationToken);

    [HttpPost("{nodeId}/{cutoffId}/ack")]
    public async Task<IActionResult> Ack(string nodeId, string cutoffId, LatchAckRequest request, CancellationToken cancellationToken)
    {
        var (status, body) = await grow.AcknowledgeLatchAsync(nodeId, cutoffId, request, cancellationToken);
        return StatusCode(status, body);
    }
}

[ApiController]
[Route("api/calibrations")]
public sealed class CalibrationsController(GrowService grow) : ControllerBase
{
    [HttpGet]
    public Task<List<CalibrationDto>> List(CancellationToken cancellationToken) => grow.CalibrationsAsync(cancellationToken);

    [HttpGet("due")]
    public Task<List<CalibrationDto>> Due(CancellationToken cancellationToken) => grow.CalibrationsDueAsync(cancellationToken);
}

[ApiController]
[Route("api/sensors/{nodeId}/{sensorId}/calibrations")]
public sealed class SensorCalibrationsController(GrowService grow) : ControllerBase
{
    [HttpGet]
    public Task<List<CalibrationDto>> List(string nodeId, string sensorId, CancellationToken cancellationToken) => grow.SensorCalibrationsAsync(nodeId, sensorId, cancellationToken);

    [HttpPost]
    public Task<CalibrationDto> Create(string nodeId, string sensorId, CalibrationWriteRequest request, CancellationToken cancellationToken) => grow.RecordCalibrationAsync(nodeId, sensorId, request, cancellationToken);
}

[ApiController]
[Route("api/system")]
public sealed class SystemController(SystemStatusBuilder status, HostMetricsState host, StatusPublisher publisher, IOptions<HostMetricsOptions> options, ISystemTimeService time, ILiveNotifier live) : ControllerBase
{
    [HttpGet("status")]
    public Task<SystemStatusDto> Get(CancellationToken cancellationToken) => status.BuildAsync(cancellationToken);

    [HttpGet("time")]
    public Task<SystemTimeDto> Time(CancellationToken cancellationToken) => time.GetAsync(cancellationToken);

    [HttpPut("time")]
    public async Task<SystemTimeDto> SetTime(UpdateSystemTimeRequest request, CancellationToken cancellationToken)
    {
        var updated = await time.UpdateAsync(request, cancellationToken);
        await live.TimeAsync(updated, cancellationToken);
        await publisher.PublishAsync(cancellationToken);
        return updated;
    }

    [HttpPost("host-metrics")]
    public async Task<IActionResult> Push(HostMetricsDocument document, CancellationToken cancellationToken)
    {
        if (options.Value.ParsedSource != HostMetricsSource.Push)
        {
            throw new ConflictException("POST /api/system/host-metrics is accepted only when HostMetrics:Source is Push.");
        }

        document.CollectedUtc ??= DateTimeOffset.UtcNow;
        host.RecordSuccess(document, DateTimeOffset.UtcNow);
        await publisher.PublishAsync(cancellationToken);
        return NoContent();
    }
}

[ApiController]
[Route("api/ui")]
public sealed class UiStateController(GrowService grow) : ControllerBase
{
    [HttpGet("snapshot")]
    public async Task<UiSnapshotDto> Snapshot(CancellationToken cancellationToken)
    {
        var snapshot = await grow.SnapshotAsync(cancellationToken);
        Response.Headers.ETag = $"\"{snapshot.SnapshotSeq}\"";
        return snapshot;
    }

    [HttpPost("restart-event")]
    public Task<RestartEventDto> Restart(UiRestartRequest request, CancellationToken cancellationToken)
        => grow.RecordUiRestartAsync(request, cancellationToken);
}

[ApiController]
[Route("api/system/restarts")]
public sealed class RestartsController(GrowService grow) : ControllerBase
{
    [HttpGet]
    public Task<List<RestartEventDto>> List(CancellationToken cancellationToken) => grow.RestartsAsync(cancellationToken);
}

[ApiController]
[Route("api/nodes/{nodeId}/desired-state")]
public sealed class DesiredStateController(GrowService grow) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(string nodeId, CancellationToken cancellationToken)
    {
        var state = await grow.DesiredStateAsync(nodeId, cancellationToken);
        var tag = $"\"{state.Revision}\"";
        var match = Request.Headers.IfNoneMatch.ToString();
        if (!string.IsNullOrWhiteSpace(match) && match.Contains(tag, StringComparison.Ordinal))
        {
            Response.Headers.ETag = tag;
            return StatusCode(StatusCodes.Status304NotModified);
        }

        Response.Headers.ETag = tag;
        return Ok(state);
    }
}

[ApiController]
[Route("api/dosing")]
public sealed class DosingController(GrowService grow) : ControllerBase
{
    [HttpGet]
    public Task<DosingStateDto> Get(CancellationToken cancellationToken) => grow.DosingAsync(cancellationToken);
}
