using System.Globalization;
using Hydrotronics.Application.Contracts;
using Hydrotronics.Application.Exceptions;
using Hydrotronics.Application.Reports;
using Hydrotronics.Domain;
using Microsoft.EntityFrameworkCore;

namespace Hydrotronics.Infrastructure.Services;

public sealed partial class ReportsService
{
    public async Task EnsureStageHistoryAsync(CancellationToken cancellationToken)
    {
        if (await db.StageHistory.AnyAsync(cancellationToken))
        {
            return;
        }

        var settings = await db.Settings.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        var stage = settings?.ActiveStageKey;
        if (string.IsNullOrWhiteSpace(stage) || !ReportSources.StageTokens.Contains(stage, StringComparer.Ordinal))
        {
            stage = "vegetative";
        }

        db.StageHistory.Add(new StageHistoryEntry
        {
            Stage = stage,
            StartedAt = time.GetUtcNow(),
            Note = "Seeded from the active stage at deploy."
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task RecordStageChangeAsync(string stage, DateTimeOffset startedAt, string? note, bool updateActive, CancellationToken cancellationToken)
    {
        var key = NormalizeStage(stage);
        var open = await db.StageHistory.Where(row => row.EndedAt == null).OrderByDescending(row => row.StartedAt).FirstOrDefaultAsync(cancellationToken);
        if (open is not null)
        {
            if (open.Stage == key && !updateActive)
            {
                return;
            }

            if (startedAt < open.StartedAt)
            {
                throw new AppValidationException("startedAt cannot be before the open stage.");
            }

            open.EndedAt = startedAt;
        }

        db.StageHistory.Add(new StageHistoryEntry
        {
            Stage = key,
            StartedAt = startedAt,
            Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim()
        });

        if (updateActive)
        {
            var profile = await db.Stages.FirstOrDefaultAsync(item => item.Key == key && item.IsGrowthStage, cancellationToken);
            if (profile is not null)
            {
                var settings = await db.Settings.FirstAsync(cancellationToken);
                settings.ActiveStageKey = profile.Key;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<ReportPageDto<StageHistoryDto>> StageHistoryAsync(
        DateTimeOffset? from,
        DateTimeOffset? to,
        int? page,
        int? pageSize,
        CancellationToken cancellationToken)
    {
        await EnsureStageHistoryAsync(cancellationToken);
        var window = ReportQuery.Resolve(time.GetUtcNow(), from, to, page, pageSize);
        var query = db.StageHistory.AsNoTracking()
            .Where(row => row.StartedAt <= window.To && (row.EndedAt == null || row.EndedAt >= window.From));
        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderByDescending(row => row.StartedAt)
            .ThenByDescending(row => row.Id)
            .Skip((window.Page - 1) * window.PageSize)
            .Take(window.PageSize)
            .ToListAsync(cancellationToken);
        return new ReportPageDto<StageHistoryDto>
        {
            Items = rows.Select(MapStage).ToList(),
            Total = total,
            Page = window.Page,
            PageSize = window.PageSize
        };
    }

    public async Task<StageHistoryDto> OpenStageAsync(StageHistoryWriteRequest request, CancellationToken cancellationToken)
    {
        var started = (request.StartedAt ?? time.GetUtcNow()).ToUniversalTime();
        await RecordStageChangeAsync(request.Stage, started, request.Note, updateActive: true, cancellationToken);
        var open = await db.StageHistory.AsNoTracking().OrderByDescending(row => row.Id).FirstAsync(cancellationToken);
        return MapStage(open);
    }

    public async Task<ReportPageDto<DosingRecordDto>> DosingRecordsAsync(
        DateTimeOffset? from,
        DateTimeOffset? to,
        string? kind,
        int? page,
        int? pageSize,
        CancellationToken cancellationToken)
    {
        var window = ReportQuery.Resolve(time.GetUtcNow(), from, to, page, pageSize);
        var query = db.DosingRecords.AsNoTracking().Where(row => row.At >= window.From && row.At <= window.To);
        if (!string.IsNullOrWhiteSpace(kind))
        {
            if (!ReportSources.DoseKinds.Contains(kind.Trim(), StringComparer.Ordinal))
            {
                return Empty<DosingRecordDto>(window);
            }

            query = query.Where(row => row.Kind == kind.Trim());
        }

        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderByDescending(row => row.At)
            .ThenByDescending(row => row.Id)
            .Skip((window.Page - 1) * window.PageSize)
            .Take(window.PageSize)
            .ToListAsync(cancellationToken);
        return new ReportPageDto<DosingRecordDto>
        {
            Items = rows.Select(MapDose).ToList(),
            Total = total,
            Page = window.Page,
            PageSize = window.PageSize
        };
    }

    public async Task<DosingRecordDto> AddDosingRecordAsync(DosingRecordWriteRequest request, CancellationToken cancellationToken)
    {
        if (!ReportSources.DoseKinds.Contains(request.Kind?.Trim() ?? "", StringComparer.Ordinal))
        {
            throw new AppValidationException("kind must be nutrientA, nutrientB, phUp, phDown, or other.");
        }

        if (request.AmountMl <= 0 || double.IsNaN(request.AmountMl) || double.IsInfinity(request.AmountMl))
        {
            throw new AppValidationException("amountMl must be greater than 0.");
        }

        ValidatePh(request.PhBefore, "phBefore");
        ValidatePh(request.PhAfter, "phAfter");
        var row = new DosingReportRecord
        {
            At = (request.Ts ?? request.At ?? time.GetUtcNow()).ToUniversalTime(),
            Kind = request.Kind!.Trim(),
            AmountMl = request.AmountMl,
            Source = "manual",
            Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(),
            PhBefore = request.PhBefore,
            PhAfter = request.PhAfter,
            EcBefore = request.EcBefore,
            EcAfter = request.EcAfter
        };
        db.DosingRecords.Add(row);
        await db.SaveChangesAsync(cancellationToken);
        return MapDose(row);
    }

    public async Task RecordAutoDoseAsync(string kind, double amountMl, DateTimeOffset at, string? note, CancellationToken cancellationToken)
    {
        if (amountMl <= 0 || !ReportSources.DoseKinds.Contains(kind, StringComparer.Ordinal))
        {
            return;
        }

        db.DosingRecords.Add(new DosingReportRecord
        {
            At = at.ToUniversalTime(),
            Kind = kind,
            AmountMl = amountMl,
            Source = "auto",
            Note = note
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<ReportPageDto<HarvestDto>> HarvestsAsync(
        DateTimeOffset? from,
        DateTimeOffset? to,
        int? page,
        int? pageSize,
        CancellationToken cancellationToken)
    {
        var window = ReportQuery.Resolve(time.GetUtcNow(), from, to, page, pageSize);
        var start = DateOnly.FromDateTime(window.From.UtcDateTime);
        var end = DateOnly.FromDateTime(window.To.UtcDateTime);
        var query = db.Harvests.AsNoTracking().Where(row => row.Date >= start && row.Date <= end);
        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderByDescending(row => row.Date)
            .ThenByDescending(row => row.Id)
            .Skip((window.Page - 1) * window.PageSize)
            .Take(window.PageSize)
            .ToListAsync(cancellationToken);
        return new ReportPageDto<HarvestDto>
        {
            Items = rows.Select(MapHarvest).ToList(),
            Total = total,
            Page = window.Page,
            PageSize = window.PageSize
        };
    }

    public async Task<HarvestDto> AddHarvestAsync(HarvestWriteRequest request, CancellationToken cancellationToken)
    {
        var row = new HarvestRecord();
        ApplyHarvest(row, request, requireDate: false);
        if (string.IsNullOrWhiteSpace(request.Date))
        {
            row.Date = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        }

        db.Harvests.Add(row);
        await db.SaveChangesAsync(cancellationToken);
        return MapHarvest(row);
    }

    public async Task<HarvestDto> UpdateHarvestAsync(long id, HarvestWriteRequest request, CancellationToken cancellationToken)
    {
        var row = await db.Harvests.FirstOrDefaultAsync(item => item.Id == id, cancellationToken)
            ?? throw new NotFoundException("Harvest not found.");
        ApplyHarvest(row, request, requireDate: false);
        await db.SaveChangesAsync(cancellationToken);
        return MapHarvest(row);
    }

    public async Task DeleteHarvestAsync(long id, CancellationToken cancellationToken)
    {
        var row = await db.Harvests.FirstOrDefaultAsync(item => item.Id == id, cancellationToken)
            ?? throw new NotFoundException("Harvest not found.");
        db.Harvests.Remove(row);
        await db.SaveChangesAsync(cancellationToken);
    }

    private static void ApplyHarvest(HarvestRecord row, HarvestWriteRequest request, bool requireDate)
    {
        if (!string.IsNullOrWhiteSpace(request.Date))
        {
            if (!DateOnly.TryParseExact(request.Date.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                throw new AppValidationException("date must be YYYY-MM-DD.");
            }

            row.Date = date;
        }
        else if (requireDate)
        {
            throw new AppValidationException("date is required.");
        }

        if (request.WeightGrams is not double weight || weight < 0 || double.IsNaN(weight) || double.IsInfinity(weight))
        {
            throw new AppValidationException("weightGrams is required and must be at least 0.");
        }

        if (request.Count is int count && count < 0)
        {
            throw new AppValidationException("count must be at least 0.");
        }

        if (!string.IsNullOrWhiteSpace(request.Grade) && !ReportSources.HarvestGrades.Contains(request.Grade.Trim(), StringComparer.Ordinal))
        {
            throw new AppValidationException("grade must be A, B, or cull.");
        }

        row.WeightGrams = weight;
        row.Count = request.Count;
        row.Grade = string.IsNullOrWhiteSpace(request.Grade) ? null : request.Grade.Trim();
        row.Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
    }

    private static string NormalizeStage(string? stage)
    {
        var key = stage?.Trim().ToLowerInvariant() ?? "";
        if (!ReportSources.StageTokens.Contains(key, StringComparer.Ordinal))
        {
            throw new AppValidationException("stage must be propagation, vegetative, flowering, fruiting, or dormant.");
        }

        return key;
    }

    private static void ValidatePh(double? value, string name)
    {
        if (value is null)
        {
            return;
        }

        if (value < 0 || value > 14 || double.IsNaN(value.Value) || double.IsInfinity(value.Value))
        {
            throw new AppValidationException($"{name} must be between 0 and 14.");
        }
    }

    private static StageHistoryDto MapStage(StageHistoryEntry row) => new()
    {
        Id = row.Id,
        Stage = row.Stage,
        StartedAt = row.StartedAt,
        EndedAt = row.EndedAt,
        Note = row.Note
    };

    private static DosingRecordDto MapDose(DosingReportRecord row) => new()
    {
        Id = row.Id,
        Ts = row.At,
        Kind = row.Kind,
        AmountMl = row.AmountMl,
        Source = row.Source,
        Note = row.Note,
        PhBefore = row.PhBefore,
        PhAfter = row.PhAfter,
        EcBefore = row.EcBefore,
        EcAfter = row.EcAfter
    };

    private static HarvestDto MapHarvest(HarvestRecord row) => new()
    {
        Id = row.Id,
        Date = row.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        WeightGrams = row.WeightGrams,
        Count = row.Count,
        Grade = row.Grade,
        Note = row.Note
    };
}
