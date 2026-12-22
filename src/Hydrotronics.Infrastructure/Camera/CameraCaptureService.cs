using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using Hydrotronics.Application.Contracts;
using Hydrotronics.Application.Exceptions;
using Hydrotronics.Application.Notifications;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Notifications;
using Hydrotronics.Infrastructure.Options;
using Hydrotronics.Infrastructure.Persistence;
using Hydrotronics.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hydrotronics.Infrastructure.Camera;

public sealed class CameraCaptureService(
    HydrotronicsDbContext db,
    LiveReadingStore liveReadings,
    ICameraFrameSource frames,
    ILiveNotifier live,
    IOptions<CameraOptions> options,
    TimeProvider time,
    IFfmpegLocator ffmpeg,
    ILogger<CameraCaptureService> logger)
{
    private readonly ILiveNotifier _live = live;
    private readonly CameraOptions _options = options.Value;

    public async Task<CameraConfigDto> ConfigAsync(CancellationToken cancellationToken)
    {
        var last = await db.CameraStills.AsNoTracking().OrderByDescending(item => item.CapturedAtUtc).Select(item => (DateTimeOffset?)item.CapturedAtUtc).FirstOrDefaultAsync(cancellationToken);
        var total = await db.CameraStills.CountAsync(cancellationToken);
        return new CameraConfigDto
        {
            Enabled = _options.Enabled,
            LocalStreamUrl = string.IsNullOrWhiteSpace(_options.LocalStreamUrl) ? null : _options.LocalStreamUrl,
            ProxyStreamUrl = "/api/camera/stream",
            CaptureLocalTimes = [.. (_options.CaptureLocalTimes is { Length: > 0 } times ? times : ["08:00", "18:00"])],
            LastCapturedAtUtc = last,
            TotalStills = total
        };
    }

    public async Task<List<CameraStillDto>> ListAsync(DateTimeOffset? from, DateTimeOffset? to, string? slot, int? limit, CancellationToken cancellationToken)
    {
        var query = db.CameraStills.AsNoTracking().AsQueryable();
        if (from is DateTimeOffset start)
        {
            query = query.Where(item => item.CapturedAtUtc >= start);
        }

        if (to is DateTimeOffset end)
        {
            query = query.Where(item => item.CapturedAtUtc <= end);
        }

        if (!string.IsNullOrWhiteSpace(slot))
        {
            var normalized = slot.Trim().ToLowerInvariant();
            if (normalized is not ("morning" or "evening" or "manual"))
            {
                throw new AppValidationException("slot must be morning, evening, or manual.");
            }

            query = query.Where(item => item.Slot == normalized);
        }

        var take = Math.Clamp(limit is > 0 ? limit.Value : 200, 1, 1000);
        var rows = await query.OrderBy(item => item.CapturedAtUtc).Take(take).ToListAsync(cancellationToken);
        return rows.Select(Map).ToList();
    }

    public async Task<(CameraStill Still, string FullPath)?> FindImageAsync(long id, CancellationToken cancellationToken)
    {
        var still = await db.CameraStills.AsNoTracking().FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (still is null)
        {
            return null;
        }

        var full = ResolvePath(still.RelativePath);
        return File.Exists(full) ? (still, full) : null;
    }

    public async Task<CameraStillDto> CaptureAsync(string slot, string? notes, CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
        {
            throw new CameraUnavailableException("Camera capture is disabled. Set Camera:Enabled to true.");
        }

        var frame = await frames.CaptureAsync(cancellationToken);
        var now = time.GetUtcNow();
        var normalized = NormalizeSlot(slot);
        var relative = RelativePath(now, normalized);
        var full = ResolvePath(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await File.WriteAllBytesAsync(full, frame.Bytes, cancellationToken);
        var (width, height) = JpegDimensions.Read(frame.Bytes);
        var still = new CameraStill
        {
            CapturedAtUtc = now,
            Slot = normalized,
            RelativePath = relative.Replace('\\', '/'),
            ContentType = string.IsNullOrWhiteSpace(frame.ContentType) ? "image/jpeg" : frame.ContentType,
            SizeBytes = frame.Bytes.LongLength,
            Width = width,
            Height = height,
            TempC = Latest(SensorMetric.Temperature),
            HumidityPct = Latest(SensorMetric.Humidity),
            VpdKpa = Latest(SensorMetric.Vpd),
            Ph = Latest(SensorMetric.Ph),
            Notes = notes
        };
        db.CameraStills.Add(still);
        await db.SaveChangesAsync(cancellationToken);
        var dto = Map(still);
        await new GuardingLiveNotifier(_live, logger).CameraStillAsync(dto, cancellationToken);
        return dto;
    }

    public async Task CaptureDueSlotsAsync(CancellationToken cancellationToken)
    {
        if (!_options.Enabled || !_options.SnapshotConfigured)
        {
            return;
        }

        var zone = GrowClock.Zone(_options.TimeZoneId);
        var local = TimeZoneInfo.ConvertTime(time.GetUtcNow(), zone);
        var today = DateOnly.FromDateTime(local.DateTime);
        var times = _options.CaptureLocalTimes is { Length: > 0 } configured ? configured : ["08:00", "18:00"];
        for (var i = 0; i < times.Length; i++)
        {
            if (!TimeOnly.TryParseExact(times[i], "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
                && !TimeOnly.TryParse(times[i], CultureInfo.InvariantCulture, out at))
            {
                continue;
            }

            if (TimeOnly.FromDateTime(local.DateTime) < at)
            {
                continue;
            }

            var slot = SlotForIndex(i);
            var startLocal = today.ToDateTime(TimeOnly.MinValue);
            var startUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(startLocal, DateTimeKind.Unspecified), zone));
            var endUtc = startUtc.AddDays(1);
            var exists = await db.CameraStills.AnyAsync(item => item.Slot == slot && item.CapturedAtUtc >= startUtc && item.CapturedAtUtc < endUtc, cancellationToken);
            if (exists)
            {
                continue;
            }

            try
            {
                await CaptureAsync(slot, null, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Scheduled camera capture for {Slot} failed.", slot);
            }
        }

        await PruneAsync(cancellationToken);
    }

    public async Task PruneAsync(CancellationToken cancellationToken)
    {
        var days = Math.Max(1, _options.RetentionDays);
        var cutoff = time.GetUtcNow().AddDays(-days);
        var stale = await db.CameraStills.Where(item => item.CapturedAtUtc < cutoff).ToListAsync(cancellationToken);
        foreach (var still in stale)
        {
            var full = ResolvePath(still.RelativePath);
            if (File.Exists(full))
            {
                File.Delete(full);
            }
        }

        if (stale.Count > 0)
        {
            db.CameraStills.RemoveRange(stale);
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<string> ExportTimelapseAsync(DateTimeOffset? from, DateTimeOffset? to, int fps, CancellationToken cancellationToken)
    {
        var binary = ffmpeg.Find();
        if (binary is null)
        {
            throw new FfmpegMissingException("ffmpeg is not installed. Install ffmpeg to export a time-lapse MP4.");
        }

        var stills = await ListAsync(from, to, null, 1000, cancellationToken);
        if (stills.Count == 0)
        {
            throw new NotFoundException("No camera stills match that time-lapse window.");
        }

        var work = Path.Combine(Path.GetTempPath(), $"hydro-timelapse-{Guid.NewGuid():N}");
        Directory.CreateDirectory(work);
        var listPath = Path.Combine(work, "frames.txt");
        var output = Path.Combine(work, "timelapse.mp4");
        var rate = Math.Clamp(fps <= 0 ? 8 : fps, 1, 60);
        await using (var writer = new StreamWriter(listPath))
        {
            foreach (var still in stills)
            {
                var image = await FindImageAsync(still.Id, cancellationToken) ?? throw new NotFoundException("A still image file is missing.");
                var escaped = image.FullPath.Replace("'", "'\\''", StringComparison.Ordinal);
                await writer.WriteLineAsync($"file '{escaped}'");
                await writer.WriteLineAsync($"duration {(1.0 / rate).ToString("0.###", CultureInfo.InvariantCulture)}");
            }

            var last = await FindImageAsync(stills[^1].Id, cancellationToken);
            if (last is not null)
            {
                var escaped = last.Value.FullPath.Replace("'", "'\\''", StringComparison.Ordinal);
                await writer.WriteLineAsync($"file '{escaped}'");
            }
        }

        var start = new ProcessStartInfo
        {
            FileName = binary,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false
        };
        start.ArgumentList.Add("-hide_banner");
        start.ArgumentList.Add("-loglevel");
        start.ArgumentList.Add("error");
        start.ArgumentList.Add("-y");
        start.ArgumentList.Add("-f");
        start.ArgumentList.Add("concat");
        start.ArgumentList.Add("-safe");
        start.ArgumentList.Add("0");
        start.ArgumentList.Add("-i");
        start.ArgumentList.Add(listPath);
        start.ArgumentList.Add("-vf");
        start.ArgumentList.Add("scale=trunc(iw/2)*2:trunc(ih/2)*2");
        start.ArgumentList.Add("-pix_fmt");
        start.ArgumentList.Add("yuv420p");
        start.ArgumentList.Add("-r");
        start.ArgumentList.Add(rate.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(output);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("ffmpeg did not start.");
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0 || !File.Exists(output))
        {
            var error = await process.StandardError.ReadToEndAsync(cancellationToken);
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? "ffmpeg could not build the time-lapse." : error.Trim());
        }

        return output;
    }

    public string ETagFor(CameraStill still, string fullPath)
    {
        var stamp = File.GetLastWriteTimeUtc(fullPath).Ticks;
        var hash = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{still.Id}:{still.SizeBytes}:{stamp}"))).ToLowerInvariant();
        return $"\"{hash[..16]}\"";
    }

    public static CameraStillDto Map(CameraStill still) => new()
    {
        Id = still.Id,
        CapturedAtUtc = still.CapturedAtUtc,
        Slot = still.Slot,
        ImageUrl = $"/api/camera/stills/{still.Id}/image",
        ContentType = still.ContentType,
        SizeBytes = still.SizeBytes,
        Width = still.Width,
        Height = still.Height,
        TempC = still.TempC,
        HumidityPct = still.HumidityPct,
        VpdKpa = still.VpdKpa,
        Ph = still.Ph,
        Notes = still.Notes
    };

    private double? Latest(SensorMetric metric)
    {
        var reading = liveReadings.LatestMetric(metric);
        return reading is { Quality: not ReadingQuality.SensorFault } ? reading.Value : null;
    }

    private string RelativePath(DateTimeOffset utc, string slot)
    {
        var stamp = utc.UtcDateTime.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture);
        return Path.Combine(utc.UtcDateTime.ToString("yyyy", CultureInfo.InvariantCulture), utc.UtcDateTime.ToString("MM", CultureInfo.InvariantCulture), utc.UtcDateTime.ToString("dd", CultureInfo.InvariantCulture), $"{stamp}_{slot}.jpg");
    }

    private string ResolvePath(string relative)
    {
        var root = Path.GetFullPath(string.IsNullOrWhiteSpace(_options.StillsDirectory) ? CameraOptions.DefaultStillsDirectory : _options.StillsDirectory);
        var full = Path.GetFullPath(Path.Combine(root, relative));
        if (!full.StartsWith(root, StringComparison.Ordinal))
        {
            throw new AppValidationException("Still path is outside the configured stills directory.");
        }

        return full;
    }

    private static string NormalizeSlot(string slot)
    {
        var normalized = string.IsNullOrWhiteSpace(slot) ? "manual" : slot.Trim().ToLowerInvariant();
        return normalized is "morning" or "evening" or "manual" ? normalized : "manual";
    }

    private static string SlotForIndex(int index) => index == 0 ? "morning" : "evening";
}

public sealed class FfmpegMissingException(string message) : Exception(message);
