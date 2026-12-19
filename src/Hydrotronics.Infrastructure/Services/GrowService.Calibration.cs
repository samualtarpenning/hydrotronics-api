using System.Text.Json;
using Hydrotronics.Application.Calibration;
using Hydrotronics.Application.Contracts;
using Hydrotronics.Application.Exceptions;
using Hydrotronics.Domain;
using Microsoft.EntityFrameworkCore;

namespace Hydrotronics.Infrastructure.Services;

public sealed partial class GrowService
{
    public async Task<CalibrationSessionDto> StartCalibrationSessionAsync(string? performedBy, CancellationToken cancellationToken)
    {
        var current = await db.CalibrationSessions.FirstOrDefaultAsync(session => session.Status == "inProgress", cancellationToken);
        if (current is not null)
        {
            return await MapSessionAsync(current, cancellationToken);
        }

        var sensor = await db.Sensors.Include(item => item.Device).FirstOrDefaultAsync(item => item.Metric == SensorMetric.Ph && item.Installed && item.Enabled, cancellationToken)
            ?? throw new NotFoundException("No installed pH sensor.");
        if (string.IsNullOrWhiteSpace(sensor.SensorId) || string.IsNullOrWhiteSpace(sensor.Device?.NodeId))
        {
            throw new NotFoundException("The pH sensor has no stable id.");
        }

        var now = time.GetUtcNow();
        var session = new CalibrationSession
        {
            Id = Guid.NewGuid(),
            Metric = "ph",
            NodeId = sensor.Device.NodeId,
            SensorId = sensor.SensorId,
            Status = "inProgress",
            StepKind = "prepare",
            PerformedBy = string.IsNullOrWhiteSpace(performedBy) ? null : performedBy.Trim(),
            StartedUtc = now,
            UpdatedUtc = now
        };
        db.CalibrationSessions.Add(session);
        await SetCalibrationPauseAsync(true, now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return await MapSessionAsync(session, cancellationToken);
    }

    public async Task<CalibrationSessionDto> CalibrationSessionAsync(CancellationToken cancellationToken)
    {
        var session = await db.CalibrationSessions.AsNoTracking().FirstOrDefaultAsync(item => item.Status == "inProgress", cancellationToken)
            ?? throw new NotFoundException("No calibration session is in progress.");
        return await MapSessionAsync(session, cancellationToken);
    }

    public async Task<CalibrationSessionDto> AdvanceCalibrationSessionAsync(CancellationToken cancellationToken)
    {
        var session = await OpenSessionAsync(cancellationToken);
        if (session.StepKind is "mid" or "low" or "high")
        {
            await RecordCalibrationAsync(session.NodeId, session.SensorId, new CalibrationWriteRequest
            {
                Kind = session.StepKind,
                PerformedBy = string.IsNullOrWhiteSpace(session.PerformedBy) ? "wizard" : session.PerformedBy,
                Result = "logged",
                PointsJson = JsonSerializer.Serialize(new { standard = PhWizard.StandardOf(session.StepKind) }),
                Notes = "Wizard capture. The server logged the point and did not send a probe command."
            }, cancellationToken);
        }

        var next = PhWizard.Next(session.StepKind, skipHigh: false);
        if (next is null)
        {
            throw new ConflictException("The finish step is completed with POST /api/calibration-wizard/session/finish.");
        }

        session.StepKind = next;
        session.UpdatedUtc = time.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        return await MapSessionAsync(session, cancellationToken);
    }

    public async Task<CalibrationSessionDto> SkipCalibrationSessionAsync(CancellationToken cancellationToken)
    {
        var session = await OpenSessionAsync(cancellationToken);
        if (session.StepKind != "high")
        {
            throw new ConflictException("Only the optional high point can be skipped.");
        }

        session.HighSkipped = true;
        session.StepKind = "finish";
        session.UpdatedUtc = time.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        return await MapSessionAsync(session, cancellationToken);
    }

    public async Task<CalibrationSessionDto> CancelCalibrationSessionAsync(CancellationToken cancellationToken)
    {
        var session = await OpenSessionAsync(cancellationToken);
        var now = time.GetUtcNow();
        session.Status = "cancelled";
        session.FinishedUtc = now;
        session.UpdatedUtc = now;
        await SetCalibrationPauseAsync(false, now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return await MapSessionAsync(session, cancellationToken);
    }

    public async Task<CalibrationSessionDto> FinishCalibrationSessionAsync(CancellationToken cancellationToken)
    {
        var session = await OpenSessionAsync(cancellationToken);
        if (session.StepKind != "finish")
        {
            throw new ConflictException("Finish is only available on the last step.");
        }

        var now = time.GetUtcNow();
        session.Status = "finished";
        session.FinishedUtc = now;
        session.UpdatedUtc = now;
        await SetCalibrationPauseAsync(false, now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return await MapSessionAsync(session, cancellationToken);
    }

    private async Task<CalibrationSession> OpenSessionAsync(CancellationToken cancellationToken)
        => await db.CalibrationSessions.FirstOrDefaultAsync(item => item.Status == "inProgress", cancellationToken)
           ?? throw new NotFoundException("No calibration session is in progress.");

    private async Task SetCalibrationPauseAsync(bool paused, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var state = await db.DosingStates.FirstOrDefaultAsync(item => item.Id == 1, cancellationToken);
        if (state is null)
        {
            state = new DosingState { Id = 1 };
            db.DosingStates.Add(state);
        }

        state.CalibrationPaused = paused;
        state.CalibrationPauseReason = paused ? "calibration" : null;
        state.CalibrationPausedUtc = paused ? now : null;
    }

    private async Task<CalibrationSessionDto> MapSessionAsync(CalibrationSession session, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var window = now.AddSeconds(-PhStability.WindowSeconds);
        var stored = await db.Readings.AsNoTracking()
            .Where(reading => reading.Metric == SensorMetric.Ph && reading.Quality != ReadingQuality.SensorFault && reading.RecordedAt >= window && reading.RecordedAt <= now)
            .Select(reading => new { reading.RecordedAt, reading.Value })
            .ToListAsync(cancellationToken);
        var live = _liveReadings.SamplesSince(window)
            .Where(reading => reading.Metric == SensorMetric.Ph && reading.Quality != ReadingQuality.SensorFault && reading.RecordedAt <= now)
            .Select(reading => new { reading.RecordedAt, reading.Value });
        var values = stored.Concat(live)
            .GroupBy(reading => (reading.RecordedAt, reading.Value))
            .Select(group => group.First().Value)
            .ToList();
        var dosing = await db.DosingStates.AsNoTracking().FirstOrDefaultAsync(item => item.Id == 1, cancellationToken);
        var index = Array.IndexOf(PhWizard.Kinds, session.StepKind);
        return new CalibrationSessionDto
        {
            Id = session.Id,
            Metric = session.Metric,
            NodeId = session.NodeId,
            SensorId = session.SensorId,
            Status = session.Status,
            Step = index < 0 ? 1 : index + 1,
            StepCount = PhWizard.Kinds.Length,
            StepKind = session.StepKind,
            StepName = PhWizard.NameOf(session.StepKind),
            Standard = PhWizard.StandardOf(session.StepKind),
            CanCapture = session.Status == "inProgress" && session.StepKind is "mid" or "low" or "high",
            CanSkip = session.Status == "inProgress" && session.StepKind == "high",
            HighSkipped = session.HighSkipped,
            PerformedBy = session.PerformedBy,
            StartedUtc = session.StartedUtc,
            UpdatedUtc = session.UpdatedUtc,
            FinishedUtc = session.FinishedUtc,
            DosingPaused = dosing?.CalibrationPaused ?? false,
            Stability = PhStability.Evaluate(values)
        };
    }
}
