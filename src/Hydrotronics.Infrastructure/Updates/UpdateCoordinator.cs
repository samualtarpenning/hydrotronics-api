using System.Text.Json;
using Hydrotronics.Application.Notifications;
using Hydrotronics.Application.Status;
using Hydrotronics.Application.Updates;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hydrotronics.Infrastructure.Updates;

public sealed class UpdateCoordinator
{
    private readonly IServiceScopeFactory _scopes;
    private readonly UpdateJobStore _jobs;
    private readonly UpdateSettingsStore _settings;
    private readonly UpdateInventoryStore _inventoryStore;
    private readonly UpdatePaths _paths;
    private readonly IGitHubReleaseClient _github;
    private readonly IKioskClient _kiosk;
    private readonly IUpdateHelper _helper;
    private readonly ILanProbe _lan;
    private readonly ILiveNotifier _live;
    private readonly IOptions<UpdatesOptions> _options;
    private readonly IConfiguration _configuration;
    private readonly TimeProvider _time;
    private readonly ILogger<UpdateCoordinator> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _jobMutation = new(1, 1);
    private readonly object _checkLock = new();
    private readonly object _jobTaskLock = new();
    private readonly CancellationTokenSource _stopping = new();
    private Task? _checkTask;
    private Task _jobTask = Task.CompletedTask;
    private Task _watchTask = Task.CompletedTask;
    private string? _watchJobId;
    private string? _checkJobId;
    private DateTimeOffset? _checkStartedUtc;
    private string? _activeJobId;
    private string? _lastAvailableFingerprint;

    public UpdateCoordinator(
        IServiceScopeFactory scopes,
        UpdateJobStore jobs,
        UpdateSettingsStore settings,
        UpdateInventoryStore inventoryStore,
        UpdatePaths paths,
        IGitHubReleaseClient github,
        IKioskClient kiosk,
        IUpdateHelper helper,
        ILanProbe lan,
        ILiveNotifier live,
        IOptions<UpdatesOptions> options,
        IConfiguration configuration,
        TimeProvider time,
        ILogger<UpdateCoordinator> logger)
    {
        _scopes = scopes;
        _jobs = jobs;
        _settings = settings;
        _inventoryStore = inventoryStore;
        _paths = paths;
        _github = github;
        _kiosk = kiosk;
        _helper = helper;
        _lan = lan;
        _live = live;
        _options = options;
        _configuration = configuration;
        _time = time;
        _logger = logger;
    }

    public bool CheckInProgress
    {
        get
        {
            lock (_checkLock)
            {
                return _checkTask is { IsCompleted: false };
            }
        }
    }

    public string? ActiveJobId => _activeJobId;

    public async Task RecoverAsync(CancellationToken cancellationToken)
    {
        var jobs = await _jobs.ListAsync(cancellationToken);
        foreach (var listed in jobs.Where(item => UpdateJobMachine.IsActiveJob(item.Status)))
        {
            var job = await _jobs.LoadAsync(listed.JobId, cancellationToken) ?? listed;
            if (await TryReconcileHelperJobAsync(job, startWatcher: true, cancellationToken))
            {
                continue;
            }

            if (await TryFinalizeAbandonedJobAsync(job, cancellationToken))
            {
                continue;
            }

            var restart = FindRestartTarget(job);
            if (restart is not null && UpdateJobMachine.IsTerminalStage(restart.Stage))
            {
                continue;
            }

            foreach (var target in job.Targets.Where(item => !UpdateJobMachine.IsTerminalStage(item.Stage)))
            {
                target.Stage = "failed";
                target.ErrorCode = UpdateCodes.InstallFailed;
                target.Message = "The API restarted before this target finished.";
                target.FinishedUtc = _time.GetUtcNow();
                UpdateJobMachine.Bump(job, target);
            }

            await CompleteJobAsync(job, cancellationToken);
        }

        var active = (await _jobs.ListAsync(cancellationToken)).FirstOrDefault(item => UpdateJobMachine.IsActiveJob(item.Status));
        _activeJobId = active?.JobId;
        var jobRunning = false;
        lock (_jobTaskLock)
        {
            jobRunning = _jobTask is { IsCompleted: false };
        }

        if (active is not null && !HelperWatchRunning && !jobRunning)
        {
            QueueJob(active.JobId);
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            _stopping.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        Task check;
        Task job;
        Task watch;
        lock (_checkLock)
        {
            check = _checkTask ?? Task.CompletedTask;
        }

        lock (_jobTaskLock)
        {
            job = _jobTask;
            watch = _watchTask;
        }

        try
        {
            await Task.WhenAll(check, job, watch).WaitAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
        {
            _logger.LogWarning(ex, "Update background work did not stop before host shutdown completed.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Update background work failed while the host was stopping.");
        }
    }

    public async Task<UpdateInventoryDto> GetInventoryAsync(string? clientVersion, string? clientId, CancellationToken cancellationToken)
    {
        await ReconcileActiveJobsAsync(cancellationToken);
        var cached = await _inventoryStore.LoadAsync<InventoryCache>(cancellationToken) ?? new InventoryCache();
        return await BuildInventoryAsync(cached, clientVersion, clientId, cancellationToken);
    }

    public async Task<object> CheckAsync(IReadOnlyList<string>? targets, string? clientVersion, string? clientId, bool auto, CancellationToken cancellationToken)
    {
        Task check;
        lock (_checkLock)
        {
            if (_checkTask is { IsCompleted: false })
            {
                check = _checkTask;
            }
            else
            {
                _checkJobId = UpdateJobMachine.NewCheckId(Guid.NewGuid().ToString("N"));
                _checkStartedUtc = _time.GetUtcNow();
                _checkTask = RunCheckAsync(targets, auto, _stopping.Token);
                check = _checkTask;
            }
        }

        var timeout = TimeSpan.FromSeconds(Math.Clamp(_options.Value.CheckTimeoutSeconds, 1, 60));
        var finished = await Task.WhenAny(check, Task.Delay(timeout, cancellationToken));
        if (finished != check)
        {
            return new UpdateCheckAcceptedDto
            {
                JobId = _checkJobId ?? "chk-pending",
                Kind = "check",
                Status = "running",
                StartedUtc = _checkStartedUtc ?? _time.GetUtcNow()
            };
        }

        await check;
        return await GetInventoryAsync(clientVersion, clientId, cancellationToken);
    }

    public async Task<UpdateInstallAcceptedDto> InstallAsync(UpdateInstallRequest request, string trigger, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_activeJobId is not null)
            {
                var active = await _jobs.LoadAsync(_activeJobId, cancellationToken);
                if (active is not null && UpdateJobMachine.IsActiveJob(active.Status))
                {
                    if (!await TryFinalizeAbandonedJobAsync(active, cancellationToken))
                    {
                        throw new UpdateProblemException(UpdateCodes.JobInProgress, $"Job {active.JobId} is still running.", jobId: active.JobId);
                    }
                }

                _activeJobId = null;
            }

            var diskActive = (await _jobs.ListAsync(cancellationToken)).FirstOrDefault(item => UpdateJobMachine.IsActiveJob(item.Status));
            if (diskActive is not null)
            {
                if (!await TryFinalizeAbandonedJobAsync(diskActive, cancellationToken))
                {
                    throw new UpdateProblemException(UpdateCodes.JobInProgress, $"Job {diskActive.JobId} is still running.", jobId: diskActive.JobId);
                }
            }

            var inventory = await GetInventoryAsync(null, null, cancellationToken);
            var selected = await ResolveInstallTargetsAsync(request, inventory, cancellationToken);
            var settings = await _settings.LoadAsync(cancellationToken);
            if (!request.Force && !UpdateSettingsValidator.IsInsideWindow(settings, _time.GetUtcNow()))
            {
                throw new UpdateProblemException(UpdateCodes.OutsideWindow, "The current time is outside installWindow.");
            }

            if (!request.Force && settings.SkipWhileActuatorsBusy && settings.BusyPolicy == "skip")
            {
                var safety = await ReadSafetyAsync(cancellationToken);
                if ((safety.ActuatorsBusy || safety.FailSafeHold) && selected.Any(UpdateTargets.IsRelayAffecting))
                {
                    throw new UpdateProblemException(UpdateCodes.BusyActuators, safety.Reason ?? "Actuators are busy.");
                }
            }

            var now = _time.GetUtcNow();
            var job = new UpdateJobDto
            {
                JobId = UpdateJobMachine.NewJobId(now, Guid.NewGuid().ToString("N")),
                Kind = "install",
                Status = "queued",
                Trigger = trigger,
                Force = request.Force,
                CreatedUtc = now,
                ServerRestart = new UpdateServerRestartDto
                {
                    Expected = selected.Contains(UpdateTargets.ServerApi)
                        || (selected.Contains(UpdateTargets.TimersService) && TimersAreInProcess())
                }
            };

            var order = 1;
            foreach (var targetId in UpdateTargets.SortForInstall(selected))
            {
                var row = inventory.Targets.First(item => item.Target == targetId);
                job.Targets.Add(new UpdateJobTargetDto
                {
                    Target = targetId,
                    Order = order++,
                    FromVersion = row.CurrentVersion,
                    ToVersion = row.AvailableVersion ?? row.CurrentVersion,
                    Stage = "queued"
                });
            }

            await _jobs.SaveAsync(job, cancellationToken);
            _activeJobId = job.JobId;
            QueueJob(job.JobId);
            return new UpdateInstallAcceptedDto
            {
                JobId = job.JobId,
                Status = "queued",
                CreatedUtc = job.CreatedUtc,
                Targets = job.Targets.Select(item => item.Target).ToList(),
                StatusUrl = "/api/v2/updates/jobs/" + job.JobId
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<UpdateJobDto> GetJobAsync(string id, CancellationToken cancellationToken)
    {
        var job = await _jobs.LoadAsync(id, cancellationToken);
        if (job is null)
        {
            throw new UpdateProblemException(UpdateCodes.JobNotFound, $"Job {id} was not found.", status: 404, jobId: id);
        }

        if (await TryReconcileHelperJobAsync(job, startWatcher: true, cancellationToken))
        {
            job = await _jobs.LoadAsync(id, cancellationToken) ?? job;
        }

        return job;
    }

    public async Task<UpdateJobListDto> ListJobsAsync(int? limit, CancellationToken cancellationToken)
    {
        await ReconcileActiveJobsAsync(cancellationToken);
        var take = UpdateJobMachine.ClampLimit(limit);
        var jobs = await _jobs.ListAsync(cancellationToken);
        return new UpdateJobListDto
        {
            Jobs = jobs.Take(take).Select(job => new UpdateJobSummaryDto
            {
                JobId = job.JobId,
                Kind = job.Kind,
                Status = job.Status,
                Trigger = job.Trigger,
                CreatedUtc = job.CreatedUtc,
                FinishedUtc = job.FinishedUtc,
                Summary = UpdateJobMachine.Summarize(job.Targets)
            }).ToList()
        };
    }

    public async Task<UpdateInstallAcceptedDto> RetryAsync(string id, string target, bool force, CancellationToken cancellationToken)
    {
        var job = await GetJobAsync(id, cancellationToken);
        var row = job.Targets.FirstOrDefault(item => item.Target == target)
            ?? throw new UpdateProblemException(UpdateCodes.UnknownTarget, $"Target {target} is not in job {id}.", status: 404, target: target, jobId: id);
        if (!UpdateJobMachine.CanRetry(row, force))
        {
            throw new UpdateProblemException(UpdateCodes.TargetNotRetryable, $"Target {target} already finished as done.", target: target, jobId: id);
        }

        var accepted = await InstallAsync(new UpdateInstallRequest
        {
            Targets = JsonSerializer.SerializeToElement(new[] { target }),
            Force = force || row.Stage != "done"
        }, "retry", cancellationToken);
        accepted.RetryOf = id;
        return accepted;
    }

    public async Task<UpdateCancelAcceptedDto> CancelAsync(string id, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var job = await GetJobAsync(id, cancellationToken);
            if (!UpdateJobMachine.CanCancel(job))
            {
                throw new UpdateProblemException(UpdateCodes.JobNotCancellable, $"Job {id} cannot be cancelled.", jobId: id);
            }

            job.CancelRequested = true;
            await SaveJobAsync(job, cancellationToken);
            return new UpdateCancelAcceptedDto { JobId = id, CancelRequested = true };
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<UpdateSettingsDto> GetSettingsAsync(CancellationToken cancellationToken) => _settings.LoadAsync(cancellationToken);

    public async Task<UpdateSettingsDto> PutSettingsAsync(UpdateSettingsDto settings, CancellationToken cancellationToken)
    {
        var valid = UpdateSettingsValidator.Validate(settings);
        await _settings.SaveAsync(valid, cancellationToken);
        return valid;
    }

    public async Task RunDueAutoCheckAsync(CancellationToken cancellationToken)
    {
        var settings = await _settings.LoadAsync(cancellationToken);
        if (settings.AutoCheck == "off")
        {
            return;
        }

        var cached = await _inventoryStore.LoadAsync<InventoryCache>(cancellationToken);
        var now = _time.GetUtcNow();
        var due = UpdateSettingsValidator.NextAutoCheckUtc(settings, cached?.LastCheckedUtc ?? now.AddDays(-8), cached?.LastCheckedUtc);
        if (cached?.LastCheckedUtc is DateTimeOffset last)
        {
            if (settings.AutoCheck == "hourly" && now < last.AddHours(1))
            {
                return;
            }

            if (settings.AutoCheck is "daily" or "weekly")
            {
                var next = UpdateSettingsValidator.NextAutoCheckUtc(settings, last, last);
                if (now < next)
                {
                    return;
                }
            }
        }

        _ = due;
        await CheckAsync(null, null, null, auto: true, cancellationToken);
        if (settings.AutoInstall)
        {
            try
            {
                await InstallAsync(new UpdateInstallRequest { Targets = JsonSerializer.SerializeToElement("all"), Force = false }, "auto", cancellationToken);
            }
            catch (UpdateProblemException ex) when (ex.Code is UpdateCodes.NothingToInstall or UpdateCodes.OutsideWindow or UpdateCodes.BusyActuators or UpdateCodes.JobInProgress)
            {
                _logger.LogInformation("Auto-install skipped: {Code}", ex.Code);
            }
        }
    }

    private async Task RunCheckAsync(IReadOnlyList<string>? targets, bool auto, CancellationToken cancellationToken)
    {
        var cache = await _inventoryStore.LoadAsync<InventoryCache>(cancellationToken) ?? new InventoryCache();
        var now = _time.GetUtcNow();
        cache.ServerHasInternet = await _github.CanReachAsync(cancellationToken);
        try
        {
            if (Wanted(targets, UpdateTargets.ServerApi) || Wanted(targets, UpdateTargets.TimersService))
            {
                await CheckApiReleaseAsync(cache, cancellationToken);
            }

            if (Wanted(targets, UpdateTargets.Kiosk))
            {
                await CheckKioskReleaseAsync(cache, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _logger.LogWarning(ex, "Update check could not finish talking to GitHub.");
            cache.ServerHasInternet = false;
        }

        cache.LastCheckedUtc = now;
        await _inventoryStore.SaveAsync(cache, cancellationToken);
        await WriteCacheIndexAsync(cache, cancellationToken);

        if (auto)
        {
            var inventory = await BuildInventoryAsync(cache, null, null, cancellationToken);
            var available = inventory.Targets
                .Where(item => item.UpdateState == "available" && item.ManagedByServer)
                .Select(item => new UpdatesAvailableTargetDto
                {
                    Target = item.Target,
                    CurrentVersion = item.CurrentVersion,
                    AvailableVersion = item.AvailableVersion
                }).ToList();
            var fingerprint = string.Join("|", available.Select(item => item.Target + "=" + item.AvailableVersion));
            if (available.Count > 0 && fingerprint != _lastAvailableFingerprint)
            {
                _lastAvailableFingerprint = fingerprint;
                await _live.UpdatesAvailableAsync(new UpdatesAvailableEventDto
                {
                    CheckedUtc = now,
                    Targets = available
                }, cancellationToken);
            }
        }
    }

    private async Task CheckApiReleaseAsync(InventoryCache cache, CancellationToken cancellationToken)
    {
        var release = await _github.GetLatestAsync(_options.Value.ApiRepo, cancellationToken);
        if (release is null)
        {
            return;
        }

        cache.ServerApi = await ToCachedAsync(UpdateTargets.ServerApi, release, "hydrotronics-api-linux-arm64.tar.gz", cancellationToken);
        var timersAsset = release.Assets.FirstOrDefault(item => item.Name == "hydrotronics-timers-linux-arm64.tar.gz");
        cache.Timers = await ToCachedAsync(
            UpdateTargets.TimersService,
            release,
            timersAsset is null ? "hydrotronics-api-linux-arm64.tar.gz" : "hydrotronics-timers-linux-arm64.tar.gz",
            cancellationToken);
        if (TimersAreInProcess())
        {
            cache.Timers.AvailableVersion = cache.ServerApi.AvailableVersion;
            cache.Timers.Sha256 = cache.ServerApi.Sha256;
            cache.Timers.SizeBytes = cache.ServerApi.SizeBytes;
            cache.Timers.AssetName = cache.ServerApi.AssetName;
        }
    }

    private async Task CheckKioskReleaseAsync(InventoryCache cache, CancellationToken cancellationToken)
    {
        var release = await FetchKioskReleaseAsync(_github, _options.Value.KioskRepo, cancellationToken);
        if (release is null)
        {
            return;
        }

        cache.Kiosk = await ToCachedAsync(UpdateTargets.Kiosk, release, "hydroponics-ui-linux-arm64.tar.gz", cancellationToken);
        string? infoVersion = null;
        string? infoCommit = null;
        var infoAsset = release.Assets.FirstOrDefault(item => item.Name == "release-info.json");
        if (infoAsset is not null)
        {
            try
            {
                var json = await _github.GetStringAsync(infoAsset.DownloadUrl, cancellationToken);
                using var document = JsonDocument.Parse(json);
                if (document.RootElement.TryGetProperty("commit", out var commit))
                {
                    infoCommit = commit.GetString();
                }

                if (document.RootElement.TryGetProperty("sha256", out var sha) && sha.GetString() is string shaText)
                {
                    cache.Kiosk.Sha256 = shaText.Trim().ToLowerInvariant();
                }

                if (document.RootElement.TryGetProperty("version", out var version) && version.GetString() is string versionText
                    && !string.IsNullOrWhiteSpace(versionText))
                {
                    infoVersion = versionText.Trim();
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException)
            {
                _logger.LogWarning(ex, "Kiosk release-info.json could not be read.");
            }
        }

        cache.Kiosk.AvailableVersion = UpdateVersions.ResolveKioskAvailableVersion(release.Tag, infoVersion, infoCommit);
    }

    internal static async Task<GitHubRelease?> FetchKioskReleaseAsync(
        IGitHubReleaseClient github,
        string repo,
        CancellationToken cancellationToken)
    {
        var latest = await github.GetLatestAsync(repo, cancellationToken);
        if (latest is not null)
        {
            return latest;
        }

        return await github.GetByTagAsync(repo, "latest", cancellationToken);
    }

    private async Task<CachedReleaseInfo> ToCachedAsync(string target, GitHubRelease release, string assetName, CancellationToken cancellationToken)
    {
        var asset = release.Assets.FirstOrDefault(item => item.Name == assetName);
        string? sha = null;
        var shaAsset = release.Assets.FirstOrDefault(item => item.Name == assetName + ".sha256");
        if (shaAsset is not null)
        {
            try
            {
                sha = Hashing.ReadSha256File(await _github.GetStringAsync(shaAsset.DownloadUrl, cancellationToken));
            }
            catch (HttpRequestException ex)
            {
                _logger.LogWarning(ex, "SHA-256 file for {Asset} could not be downloaded.", assetName);
            }
        }

        return new CachedReleaseInfo
        {
            Target = target,
            AvailableVersion = UpdateVersions.NormalizeSemver(release.Tag) ?? release.Tag,
            ReleaseNotes = release.Body,
            ReleasedUtc = release.PublishedUtc,
            ReleaseUrl = release.HtmlUrl,
            SizeBytes = asset?.Size,
            Sha256 = sha,
            AssetName = asset?.Name,
            Tag = release.Tag,
            CheckedUtc = _time.GetUtcNow()
        };
    }

    private async Task<UpdateInventoryDto> BuildInventoryAsync(InventoryCache cache, string? clientVersion, string? clientId, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        var settings = await _settings.LoadAsync(cancellationToken);
        var safety = await ReadSafetyAsync(cancellationToken);
        var outsideWindow = !UpdateSettingsValidator.IsInsideWindow(settings, now);
        var kiosk = await _kiosk.ProbeAsync(cancellationToken);
        var cameraOnline = _options.Value.ProbeLan && await _lan.HttpOkAsync(_options.Value.CameraHealthUrl, cancellationToken);
        var timersRemote = !TimersAreInProcess();
        var timersOnline = !timersRemote || await _lan.HttpOkAsync(_options.Value.TimersHealthUrl, cancellationToken);
        var serverVersion = ReadInstalledVersion(_options.Value.ServerAppDir) ?? ServerVersion.Current;
        // After PR #16 the supported default is in-process timers on :8080. In that
        // mode timers-service is the same build as server-api and is installed with it.
        var timersVersion = timersRemote
            ? ReadInstalledVersion(_options.Value.TimersAppDir) ?? serverVersion
            : serverVersion;

        var targets = new List<UpdateTargetDto>
        {
            BuildManaged(
                UpdateTargets.ServerApi, "Server API", "helper",
                serverVersion, cache.ServerApi, online: true, cache.LastCheckedUtc, safety, outsideWindow, settings),
            BuildManaged(
                UpdateTargets.TimersService, "Timers service", "helper",
                timersVersion, cache.Timers, timersOnline, cache.LastCheckedUtc, safety, outsideWindow, settings),
            BuildKiosk(kiosk, cache, safety, outsideWindow, settings),
            new()
            {
                Target = UpdateTargets.Camera,
                DisplayName = "Camera node",
                InstallMethod = "ssh-push",
                CurrentVersion = null,
                AvailableVersion = null,
                RestartRequired = true,
                Online = cameraOnline,
                LastCheckedUtc = cache.LastCheckedUtc,
                UpdateState = "blocked",
                BlockedReason = UpdateCodes.NoReleaseSource,
                ManagedByServer = true
            }
        };

        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
        var devices = await db.Devices.AsNoTracking().OrderBy(item => item.Name).ToListAsync(cancellationToken);
        foreach (var device in devices)
        {
            if (device.Role is DeviceRole.RelayNode or DeviceRole.Combined)
            {
                targets.Add(EspTarget(UpdateTargets.RelayEsp(device.Id), device, cache.LastCheckedUtc));
            }

            if (device.Role == DeviceRole.SensorNode)
            {
                targets.Add(EspTarget(UpdateTargets.SensorEsp(device.Id), device, cache.LastCheckedUtc));
            }
        }

        var desktopCurrent = string.Equals(clientId, "desktop", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrWhiteSpace(clientVersion)
            ? clientVersion
            : null;
        targets.Add(new UpdateTargetDto
        {
            Target = UpdateTargets.Desktop,
            DisplayName = "Desktop app",
            InstallMethod = "client-self-update",
            CurrentVersion = desktopCurrent,
            AvailableVersion = null,
            RestartRequired = true,
            Online = true,
            LastCheckedUtc = cache.LastCheckedUtc,
            UpdateState = "unknown",
            ManagedByServer = false
        });

        return new UpdateInventoryDto
        {
            LastCheckedUtc = cache.LastCheckedUtc,
            CheckInProgress = CheckInProgress,
            ActiveJobId = _activeJobId,
            ServerHasInternet = cache.ServerHasInternet,
            Targets = targets
        };
    }

    private UpdateTargetDto BuildManaged(
        string target,
        string displayName,
        string method,
        string? current,
        CachedReleaseInfo? release,
        bool online,
        DateTimeOffset? checkedUtc,
        UpdateSafetySnapshot safety,
        bool outsideWindow,
        UpdateSettingsDto settings)
    {
        var available = release?.AvailableVersion;
        var newer = UpdateVersions.SemverNewer(available, current);
        var state = release is null ? "unknown" : newer ? "available" : "up-to-date";
        string? blocked = null;
        if (!online)
        {
            state = "blocked";
            blocked = UpdateCodes.TargetOffline;
        }
        else if (_activeJobId is not null)
        {
            state = "updating";
        }
        else if (outsideWindow && settings.InstallWindow is not null && newer)
        {
            blocked = UpdateCodes.OutsideWindow;
        }
        else if ((safety.ActuatorsBusy || safety.FailSafeHold) && UpdateTargets.IsRelayAffecting(target) && newer)
        {
            blocked = UpdateCodes.BusyActuators;
        }

        return new UpdateTargetDto
        {
            Target = target,
            DisplayName = displayName,
            InstallMethod = method,
            CurrentVersion = current,
            AvailableVersion = available,
            ReleaseNotes = release?.ReleaseNotes,
            ReleasedUtc = release?.ReleasedUtc,
            ReleaseUrl = release?.ReleaseUrl,
            SizeBytes = release?.SizeBytes,
            Sha256 = release?.Sha256,
            RestartRequired = true,
            Online = online,
            LastCheckedUtc = checkedUtc,
            UpdateState = state,
            BlockedReason = blocked,
            ManagedByServer = true
        };
    }

    private UpdateTargetDto BuildKiosk(KioskStatus kiosk, InventoryCache cache, UpdateSafetySnapshot safety, bool outsideWindow, UpdateSettingsDto settings)
    {
        _ = safety;
        var current = UpdateVersions.DisplayKioskVersion(kiosk.ReleaseVersion, kiosk.InstalledSha256);
        var available = cache.Kiosk?.AvailableVersion;
        if (UpdateVersions.IsSha256(available))
        {
            available = UpdateVersions.ShortCommit(available);
        }

        var upToDate = UpdateVersions.KioskIsUpToDate(kiosk.InstalledSha256, cache.Kiosk?.Sha256, current, available);
        var newer = cache.Kiosk is not null && !upToDate;
        var state = cache.Kiosk is null ? "unknown" : newer ? "available" : "up-to-date";
        string? blocked = null;
        if (!kiosk.Online)
        {
            state = kiosk.Online ? state : "unknown";
            if (!kiosk.Online && _options.Value.ProbeLan)
            {
                blocked = UpdateCodes.TargetOffline;
            }
        }

        if (_activeJobId is not null)
        {
            state = "updating";
        }
        else if (outsideWindow && settings.InstallWindow is not null && newer)
        {
            blocked ??= UpdateCodes.OutsideWindow;
        }

        return new UpdateTargetDto
        {
            Target = UpdateTargets.Kiosk,
            DisplayName = "Touchscreen kiosk",
            InstallMethod = "ssh-push",
            CurrentVersion = current,
            AvailableVersion = available,
            ReleaseNotes = cache.Kiosk?.ReleaseNotes,
            ReleasedUtc = cache.Kiosk?.ReleasedUtc,
            ReleaseUrl = cache.Kiosk?.ReleaseUrl,
            SizeBytes = cache.Kiosk?.SizeBytes,
            Sha256 = cache.Kiosk?.Sha256,
            RestartRequired = true,
            Online = kiosk.Online,
            LastCheckedUtc = cache.LastCheckedUtc,
            UpdateState = state,
            BlockedReason = blocked,
            ManagedByServer = true
        };
    }

    private static UpdateTargetDto EspTarget(string target, Device device, DateTimeOffset? checkedUtc) => new()
    {
        Target = target,
        DisplayName = device.Name,
        InstallMethod = "esp-ota",
        CurrentVersion = string.IsNullOrWhiteSpace(device.FirmwareVersion) ? null : device.FirmwareVersion,
        RestartRequired = true,
        Online = device.Status == DeviceStatus.Online,
        LastCheckedUtc = checkedUtc,
        UpdateState = "blocked",
        BlockedReason = UpdateCodes.OtaUnsupported,
        ManagedByServer = true
    };

    private async Task<List<string>> ResolveInstallTargetsAsync(UpdateInstallRequest request, UpdateInventoryDto inventory, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        var known = inventory.Targets.Select(item => item.Target).ToHashSet(StringComparer.Ordinal);
        List<string> requested;
        var all = false;
        if (request.Targets.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            throw new UpdateProblemException(UpdateCodes.UnknownTarget, "targets is required.");
        }

        requested = ParseTargets(request.Targets, known, out all);

        if (all)
        {
            requested = inventory.Targets
                .Where(item => item.ManagedByServer && item.UpdateState == "available" && item.BlockedReason is null)
                .Select(item => item.Target)
                .ToList();
        }

        if (requested.Count == 0)
        {
            throw new UpdateProblemException(UpdateCodes.NothingToInstall, "No selected target has an update.");
        }

        foreach (var target in requested)
        {
            if (!known.Contains(target) && !UpdateTargets.IsKnownShape(target))
            {
                throw new UpdateProblemException(UpdateCodes.UnknownTarget, $"Unknown target {target}.", target: target);
            }

            if (!known.Contains(target))
            {
                throw new UpdateProblemException(UpdateCodes.UnknownTarget, $"Unknown target {target}.", target: target);
            }

            if (target == UpdateTargets.Desktop)
            {
                throw new UpdateProblemException(UpdateCodes.ClientManaged, "The desktop app updates itself.", target: target);
            }

            if (UpdateTargets.IsEsp(target) || target == UpdateTargets.Camera)
            {
                if (!all)
                {
                    var code = UpdateTargets.IsEsp(target) ? UpdateCodes.OtaUnsupported : UpdateCodes.OtaUnsupported;
                    throw new UpdateProblemException(code, $"{target} cannot be installed by the server in this phase.", status: 422, target: target);
                }
            }
        }

        if (all)
        {
            requested = requested.Where(item => item != UpdateTargets.Desktop && !UpdateTargets.IsEsp(item) && item != UpdateTargets.Camera).ToList();
        }

        var installable = new List<string>();
        foreach (var target in requested)
        {
            var row = inventory.Targets.First(item => item.Target == target);
            if (!row.Online && target is UpdateTargets.Kiosk or UpdateTargets.Camera || UpdateTargets.IsEsp(target) && !row.Online)
            {
                throw new UpdateProblemException(UpdateCodes.TargetOffline, $"{target} is offline.", status: 409, target: target);
            }

            if (!request.Force && row.UpdateState == "up-to-date")
            {
                continue;
            }

            installable.Add(target);
        }

        if (installable.Count == 0)
        {
            throw new UpdateProblemException(UpdateCodes.NothingToInstall, "Selected targets are already up to date.");
        }

        if (installable.Contains(UpdateTargets.ServerApi) && !await _helper.IsAvailableAsync(cancellationToken)
            && !string.Equals(_options.Value.HelperMode, "simulate", StringComparison.OrdinalIgnoreCase))
        {
            throw new UpdateProblemException(UpdateCodes.HelperUnavailable, "The root updater helper is not installed.");
        }

        return installable;
    }

    private static List<string> ParseTargets(JsonElement element, HashSet<string> known, out bool all)
    {
        all = false;
        if (element.ValueKind == JsonValueKind.String)
        {
            var text = element.GetString() ?? "";
            if (text.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                all = true;
                return known.ToList();
            }

            return [text];
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            return element.EnumerateArray().Select(item => item.GetString() ?? "").Where(item => item.Length > 0).ToList();
        }

        throw new UpdateProblemException(UpdateCodes.UnknownTarget, "targets must be an array or \"all\".");
    }

    private async Task RunJobAsync(string jobId, CancellationToken cancellationToken)
    {
        var handedOffToHelper = false;
        try
        {
            var job = await _jobs.LoadAsync(jobId, cancellationToken);
            if (job is null)
            {
                return;
            }

            job.Status = "running";
            job.StartedUtc ??= _time.GetUtcNow();
            await SaveJobAsync(job, cancellationToken);

            foreach (var order in job.Targets.Select(item => item.Order).OrderBy(item => item).ToList())
            {
                job = (await _jobs.LoadAsync(jobId, cancellationToken))!;
                var target = job.Targets.First(item => item.Order == order);
                if (job.CancelRequested && target.Stage == "queued")
                {
                    UpdateJobMachine.SkipQueued(job, UpdateCodes.Cancelled, "Skipped because the job was cancelled.", _time.GetUtcNow());
                    await SaveJobAsync(job, cancellationToken);
                    break;
                }

                if (UpdateJobMachine.IsTerminalStage(target.Stage))
                {
                    continue;
                }

                await RunTargetAsync(job, target, cancellationToken);
                job = (await _jobs.LoadAsync(jobId, cancellationToken))!;
                var finished = job.Targets.First(item => item.Target == target.Target);
                if (finished.ErrorCode == UpdateCodes.RollbackFailed)
                {
                    UpdateJobMachine.SkipQueued(job, UpdateCodes.RollbackFailed, "Stopped because rollback failed.", _time.GetUtcNow());
                    await SaveJobAsync(job, cancellationToken);
                    await RaiseRollbackAlertAsync(job, finished, cancellationToken);
                    break;
                }

                if (HelperOwnsJob(job, finished))
                {
                    handedOffToHelper = true;
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogInformation("Update job {JobId} stopped because the host is shutting down.", jobId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Update job {JobId} failed before it could finish.", jobId);
        }
        finally
        {
            if (!handedOffToHelper)
            {
                await EnsureJobFinalizedAsync(jobId, CancellationToken.None);
            }
        }
    }

    private void QueueJob(string jobId)
    {
        lock (_jobTaskLock)
        {
            _jobTask = Task.Run(() => RunJobAsync(jobId, _stopping.Token), CancellationToken.None);
        }
    }

    private async Task RunTargetAsync(UpdateJobDto job, UpdateJobTargetDto target, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        target.StartedUtc = now;
        target.Attempts++;
        await SetStageAsync(job, target, "waiting-safe-state", null, "Checking install window and actuator safety.", cancellationToken);

        var settings = await _settings.LoadAsync(cancellationToken);
        if (!job.Force && !UpdateSettingsValidator.IsInsideWindow(settings, _time.GetUtcNow()))
        {
            await FinishTargetAsync(job, target, "skipped", UpdateCodes.OutsideWindow, "Outside the install window.", cancellationToken);
            return;
        }

        if (UpdateTargets.IsRelayAffecting(target.Target) || settings.SkipWhileActuatorsBusy)
        {
            var allowed = await WaitForSafeStateAsync(job, target, settings, cancellationToken);
            if (!allowed)
            {
                return;
            }
        }

        try
        {
            if (target.Target == UpdateTargets.Kiosk)
            {
                await InstallKioskAsync(job, target, cancellationToken);
            }
            else if (target.Target == UpdateTargets.TimersService)
            {
                await InstallTimersAsync(job, target, cancellationToken);
            }
            else if (target.Target == UpdateTargets.ServerApi)
            {
                await InstallServerAsync(job, target, cancellationToken);
            }
            else if (UpdateTargets.IsEsp(target.Target) || target.Target == UpdateTargets.Camera)
            {
                await FinishTargetAsync(job, target, "skipped", UpdateCodes.OtaUnsupported, "This target cannot be installed in Phase 1.", cancellationToken);
            }
            else
            {
                await FinishTargetAsync(job, target, "failed", UpdateCodes.UnknownTarget, "Unknown target.", cancellationToken);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Update target {Target} failed.", target.Target);
            var code = ex.Message.Contains("SHA-256", StringComparison.OrdinalIgnoreCase) ? UpdateCodes.ChecksumMismatch
                : ex.Message.Contains("scp", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("kiosk", StringComparison.OrdinalIgnoreCase) ? UpdateCodes.PushFailed
                : UpdateCodes.InstallFailed;
            await FinishTargetAsync(job, target, "failed", code, ex.Message, cancellationToken);
        }
    }

    private async Task<bool> WaitForSafeStateAsync(UpdateJobDto job, UpdateJobTargetDto target, UpdateSettingsDto settings, CancellationToken cancellationToken)
    {
        if (job.Force)
        {
            return true;
        }

        var busyApplies = settings.SkipWhileActuatorsBusy || UpdateTargets.IsRelayAffecting(target.Target);
        if (!busyApplies)
        {
            return true;
        }

        var deadline = _time.GetUtcNow().AddMinutes(Math.Max(1, settings.BusyWaitMaxMinutes));
        while (true)
        {
            var safety = await ReadSafetyAsync(cancellationToken);
            var blocked = safety.FailSafeHold && UpdateTargets.IsRelayAffecting(target.Target)
                || safety.ActuatorsBusy && settings.SkipWhileActuatorsBusy;
            if (!blocked)
            {
                return true;
            }

            if (settings.BusyPolicy == "proceed" && !UpdateTargets.IsEsp(target.Target) && !safety.FailSafeHold)
            {
                return true;
            }

            if (settings.BusyPolicy == "skip" && !safety.FailSafeHold)
            {
                await FinishTargetAsync(job, target, "skipped", UpdateCodes.BusyActuators, safety.Reason ?? "Actuators are busy.", cancellationToken);
                return false;
            }

            if (_time.GetUtcNow() >= deadline)
            {
                await FinishTargetAsync(job, target, "skipped", UpdateCodes.BusyActuators, safety.Reason ?? "Timed out waiting for a safe state.", cancellationToken);
                return false;
            }

            await SetStageAsync(job, target, "waiting-safe-state", null, safety.Reason, cancellationToken);
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            job = (await _jobs.LoadAsync(job.JobId, cancellationToken))!;
            target = job.Targets.First(item => item.Target == target.Target);
        }
    }

    private async Task InstallKioskAsync(UpdateJobDto job, UpdateJobTargetDto target, CancellationToken cancellationToken)
    {
        var cache = await _inventoryStore.LoadAsync<InventoryCache>(cancellationToken) ?? new InventoryCache();
        if (cache.Kiosk?.Sha256 is null || cache.Kiosk.AssetName is null)
        {
            await CheckKioskReleaseAsync(cache, cancellationToken);
            await _inventoryStore.SaveAsync(cache, cancellationToken);
        }

        if (cache.Kiosk?.AssetName is null || cache.Kiosk.Sha256 is null)
        {
            throw new InvalidOperationException("Kiosk release metadata is missing.");
        }

        var file = await EnsureCachedAsync(job, target, cache.Kiosk, _options.Value.KioskRepo, cancellationToken);
        await SetStageAsync(job, target, "pushing", 0, "Copying the kiosk tarball over SSH.", cancellationToken);
        var progress = CreateProgressSink(job, target, "pushing", "Copying the kiosk tarball over SSH.", throttle: false);
        try
        {
            await _kiosk.PushAndInstallAsync(file, cache.Kiosk.Sha256, progress, cancellationToken);
        }
        finally
        {
            await progress.FlushAsync();
        }

        await SetStageAsync(job, target, "health-check", null, "Checking the kiosk installed SHA-256.", cancellationToken);
        var status = await _kiosk.ProbeAsync(cancellationToken);
        if (!status.Online || !string.Equals(status.InstalledSha256, cache.Kiosk.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            target.RolledBackTo = target.FromVersion;
            await FinishTargetAsync(job, target, "rolled-back", UpdateCodes.HealthFailedRolledBack, "Kiosk health check failed or the installed SHA did not match.", cancellationToken);
            return;
        }

        await FinishTargetAsync(job, target, "done", null, "Kiosk updated.", cancellationToken);
    }

    private async Task InstallTimersAsync(UpdateJobDto job, UpdateJobTargetDto target, CancellationToken cancellationToken)
    {
        if (TimersAreInProcess())
        {
            if (job.Targets.Any(item => item.Target == UpdateTargets.ServerApi))
            {
                await FinishTargetAsync(job, target, "skipped", null, "Timers run in-process with the server API and are installed together with server-api.", cancellationToken);
                return;
            }

            await InstallServerAsync(job, target, cancellationToken);
            return;
        }

        var cache = await _inventoryStore.LoadAsync<InventoryCache>(cancellationToken) ?? new InventoryCache();
        if (cache.Timers is null)
        {
            await CheckApiReleaseAsync(cache, cancellationToken);
            await _inventoryStore.SaveAsync(cache, cancellationToken);
        }

        if (cache.Timers is null)
        {
            throw new InvalidOperationException("Timers release metadata is missing.");
        }

        await EnsureCachedAsync(job, target, cache.Timers, _options.Value.ApiRepo, cancellationToken);
        await SetStageAsync(job, target, "installing", null, "Running hydrotronics-timers-update.", cancellationToken);
        await _helper.InstallTimersAsync(cache.Timers.Tag ?? cache.Timers.AvailableVersion ?? "", job.Force, cancellationToken);
        // hydrotronics-timers-update already waits for /health before exiting 0.
        await FinishTargetAsync(job, target, "done", null, "Updated successfully", cancellationToken);
    }

    private async Task InstallServerAsync(UpdateJobDto job, UpdateJobTargetDto target, CancellationToken cancellationToken)
    {
        var cache = await _inventoryStore.LoadAsync<InventoryCache>(cancellationToken) ?? new InventoryCache();
        if (cache.ServerApi is null)
        {
            await CheckApiReleaseAsync(cache, cancellationToken);
            await _inventoryStore.SaveAsync(cache, cancellationToken);
        }

        if (cache.ServerApi is not null)
        {
            await EnsureCachedAsync(job, target, cache.ServerApi, _options.Value.ApiRepo, cancellationToken);
        }

        await SetStageAsync(job, target, "installing", null, "Starting the root updater helper.", cancellationToken);
        job.ServerRestart.Expected = true;
        job.ServerRestart.StartedUtc = _time.GetUtcNow();
        job.HelperStartedUtc = job.ServerRestart.StartedUtc;
        target.Stage = "restarting";
        UpdateJobMachine.Bump(job, target);
        await SaveJobAsync(job, cancellationToken);
        await PublishProgressAsync(job, target, cancellationToken);

        if (string.Equals(_options.Value.HelperMode, "simulate", StringComparison.OrdinalIgnoreCase))
        {
            await FinishTargetAsync(job, target, "done", null, "Simulated server-api install.", cancellationToken);
            return;
        }

        if (!await _helper.IsAvailableAsync(cancellationToken))
        {
            await FinishTargetAsync(job, target, "failed", UpdateCodes.HelperUnavailable, "The root updater helper is not installed.", cancellationToken);
            return;
        }

        await _helper.StartServerUpdateAsync(job.JobId, cancellationToken);
        StartHelperWatcher(job.JobId);
    }

    private async Task<string> EnsureCachedAsync(UpdateJobDto job, UpdateJobTargetDto target, CachedReleaseInfo release, string repo, CancellationToken cancellationToken)
    {
        var version = release.AvailableVersion ?? release.Tag ?? "unknown";
        var dir = _paths.CacheDir(release.Target, version);
        Directory.CreateDirectory(dir);
        var assetName = release.AssetName ?? throw new InvalidOperationException("Release asset name is missing.");
        var path = Path.Combine(dir, assetName);
        if (File.Exists(path) && release.Sha256 is not null)
        {
            var existing = await Hashing.Sha256FileAsync(path, cancellationToken);
            if (string.Equals(existing, release.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                await SetStageAsync(job, target, "verifying", 100, "Cache hit; verifying SHA-256.", cancellationToken);
                return path;
            }
        }

        var githubRelease = await _github.GetByTagAsync(repo, release.Tag ?? version, cancellationToken)
            ?? await _github.GetLatestAsync(repo, cancellationToken)
            ?? throw new InvalidOperationException("GitHub release was not found.");
        var asset = githubRelease.Assets.FirstOrDefault(item => item.Name == assetName)
            ?? throw new InvalidOperationException("Release asset was not found.");

        await SetStageAsync(job, target, "downloading", 0, "Server downloading " + assetName + " from GitHub.", cancellationToken);
        var progress = CreateProgressSink(job, target, "downloading", "Server downloading " + assetName + " from GitHub.", throttle: true);
        try
        {
            await _github.DownloadAsync(asset.DownloadUrl, path, progress, cancellationToken);
        }
        finally
        {
            await progress.FlushAsync();
        }

        await SetStageAsync(job, target, "verifying", null, "Verifying SHA-256.", cancellationToken);
        var actual = await Hashing.Sha256FileAsync(path, cancellationToken);
        if (release.Sha256 is not null && !string.Equals(actual, release.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(path);
            throw new InvalidOperationException("SHA-256 mismatch; nothing was changed.");
        }

        release.Sha256 ??= actual;
        return path;
    }

    private async Task ReconcileActiveJobsAsync(CancellationToken cancellationToken)
    {
        var jobs = await _jobs.ListAsync(cancellationToken);
        foreach (var listed in jobs.Where(item => UpdateJobMachine.IsActiveJob(item.Status)))
        {
            var job = await _jobs.LoadAsync(listed.JobId, cancellationToken) ?? listed;
            await TryReconcileHelperJobAsync(job, startWatcher: true, cancellationToken);
        }

        var active = (await _jobs.ListAsync(cancellationToken)).FirstOrDefault(item => UpdateJobMachine.IsActiveJob(item.Status));
        _activeJobId = active?.JobId;
    }

    private async Task<bool> TryReconcileHelperJobAsync(UpdateJobDto job, bool startWatcher, CancellationToken cancellationToken)
    {
        if (!UpdateJobMachine.IsActiveJob(job.Status))
        {
            return false;
        }

        if (string.Equals(_options.Value.HelperMode, "simulate", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var target = FindRestartTarget(job);
        if (target is null || !HelperOwnsJob(job, target))
        {
            return false;
        }

        if (job.HelperExitCode is int exitCode)
        {
            await ApplyHelperResultAsync(job, target, exitCode, cancellationToken);
            return true;
        }

        if (IsHelperSuccessStage(target.Stage))
        {
            await ApplyHelperResultAsync(job, target, 0, cancellationToken);
            return true;
        }

        if (startWatcher)
        {
            StartHelperWatcher(job.JobId);
        }

        return true;
    }

    private async Task ApplyHelperResultAsync(UpdateJobDto job, UpdateJobTargetDto target, int exitCode, CancellationToken cancellationToken)
    {
        job = await _jobs.LoadAsync(job.JobId, cancellationToken) ?? job;
        target = FindRestartTarget(job) ?? target;
        if (!UpdateJobMachine.IsActiveJob(job.Status) && UpdateJobMachine.IsTerminalStage(target.Stage))
        {
            return;
        }

        if (UpdateJobMachine.IsTerminalStage(target.Stage) && target.Stage == "done" && exitCode == 0)
        {
            job.ServerRestart.BackOnlineUtc ??= _time.GetUtcNow();
            await ContinueOrCompleteAfterRestartAsync(job, cancellationToken);
            return;
        }

        if (exitCode == 0)
        {
            job.ServerRestart.BackOnlineUtc = _time.GetUtcNow();
            await FinishTargetAsync(job, target, "done", null, "Updated successfully", cancellationToken);
            job = await _jobs.LoadAsync(job.JobId, cancellationToken) ?? job;
            await ContinueOrCompleteAfterRestartAsync(job, cancellationToken);
            return;
        }

        await FinishTargetAsync(
            job,
            target,
            "failed",
            UpdateCodes.InstallFailed,
            "hydrotronics-update finished with exit " + exitCode + ".",
            cancellationToken);
        job = await _jobs.LoadAsync(job.JobId, cancellationToken) ?? job;
        UpdateJobMachine.SkipQueued(job, UpdateCodes.InstallFailed, "Skipped because the server update failed.", _time.GetUtcNow());
        await CompleteJobAsync(job, cancellationToken);
    }

    private async Task ContinueOrCompleteAfterRestartAsync(UpdateJobDto job, CancellationToken cancellationToken)
    {
        job = await _jobs.LoadAsync(job.JobId, cancellationToken) ?? job;
        if (job.Targets.All(item => UpdateJobMachine.IsTerminalStage(item.Stage)))
        {
            await CompleteJobAsync(job, cancellationToken);
            return;
        }

        job.Status = "running";
        job.FinishedUtc = null;
        await SaveJobAsync(job, cancellationToken);
        _activeJobId = job.JobId;
        QueueJob(job.JobId);
    }

    private void StartHelperWatcher(string jobId)
    {
        lock (_jobTaskLock)
        {
            if (_watchTask is { IsCompleted: false } && string.Equals(_watchJobId, jobId, StringComparison.Ordinal))
            {
                return;
            }

            _watchJobId = jobId;
            _watchTask = Task.Run(() => WatchHelperAsync(jobId, _stopping.Token), CancellationToken.None);
        }
    }

    private bool HelperWatchRunning
    {
        get
        {
            lock (_jobTaskLock)
            {
                return _watchTask is { IsCompleted: false };
            }
        }
    }

    private async Task WatchHelperAsync(string jobId, CancellationToken cancellationToken)
    {
        var timeout = TimeSpan.FromSeconds(Math.Clamp(_options.Value.HelperWatchTimeoutSeconds, 1, 600));
        var poll = TimeSpan.FromMilliseconds(Math.Clamp(_options.Value.HelperWatchPollMilliseconds, 50, 5000));
        var deadline = _time.GetUtcNow() + timeout;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var job = await _jobs.LoadAsync(jobId, cancellationToken);
                if (job is null || !UpdateJobMachine.IsActiveJob(job.Status))
                {
                    return;
                }

                var target = FindRestartTarget(job);
                if (target is null || UpdateJobMachine.IsTerminalStage(target.Stage))
                {
                    if (job.Targets.All(item => UpdateJobMachine.IsTerminalStage(item.Stage)))
                    {
                        await CompleteJobAsync(job, cancellationToken);
                    }

                    return;
                }

                if (job.HelperExitCode is int exitCode)
                {
                    await ApplyHelperResultAsync(job, target, exitCode, cancellationToken);
                    return;
                }

                if (IsHelperSuccessStage(target.Stage))
                {
                    await ApplyHelperResultAsync(job, target, 0, cancellationToken);
                    return;
                }

                if (_time.GetUtcNow() >= deadline)
                {
                    await FinishHelperWatchTimeoutAsync(job, target, cancellationToken);
                    return;
                }

                await Task.Delay(poll, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogInformation("Stopped watching updater helper for job {JobId} because the host is shutting down.", jobId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Updater helper watcher failed for job {JobId}.", jobId);
        }
    }

    private async Task FinishHelperWatchTimeoutAsync(UpdateJobDto job, UpdateJobTargetDto target, CancellationToken cancellationToken)
    {
        job = await _jobs.LoadAsync(job.JobId, cancellationToken) ?? job;
        target = FindRestartTarget(job) ?? target;
        if (job.HelperExitCode is int exitCode)
        {
            await ApplyHelperResultAsync(job, target, exitCode, cancellationToken);
            return;
        }

        var running = ReadInstalledVersion(_options.Value.ServerAppDir) ?? ServerVersion.Current;
        if (VersionMatches(running, target.ToVersion))
        {
            job.ServerRestart.BackOnlineUtc = _time.GetUtcNow();
            await FinishTargetAsync(job, target, "done", null, "Updated successfully", cancellationToken);
            job = await _jobs.LoadAsync(job.JobId, cancellationToken) ?? job;
            await ContinueOrCompleteAfterRestartAsync(job, cancellationToken);
            return;
        }

        await FinishTargetAsync(
            job,
            target,
            "failed",
            UpdateCodes.HelperTimeout,
            "The updater helper gave no result before the watch timeout.",
            cancellationToken);
        job = await _jobs.LoadAsync(job.JobId, cancellationToken) ?? job;
        UpdateJobMachine.SkipQueued(job, UpdateCodes.HelperTimeout, "Skipped because the updater helper timed out.", _time.GetUtcNow());
        await CompleteJobAsync(job, cancellationToken);
    }

    private UpdateJobTargetDto? FindRestartTarget(UpdateJobDto job)
    {
        var pending = job.Targets.FirstOrDefault(item => IsRestartTarget(item) && !UpdateJobMachine.IsTerminalStage(item.Stage));
        if (pending is not null)
        {
            return pending;
        }

        return job.Targets.FirstOrDefault(IsRestartTarget);
    }

    private bool IsRestartTarget(UpdateJobTargetDto target)
        => target.Target == UpdateTargets.ServerApi
            || (target.Target == UpdateTargets.TimersService && TimersAreInProcess());

    private static bool IsHelperSuccessStage(string? stage)
        => stage is "succeeded";

    private static bool VersionMatches(string running, string? expected)
        => UpdateVersions.SameSemver(running, expected)
            || (!string.IsNullOrWhiteSpace(expected) && running.Contains(expected.TrimStart('v'), StringComparison.OrdinalIgnoreCase));

    private async Task CompleteJobAsync(UpdateJobDto job, CancellationToken cancellationToken)
    {
        if (UpdateJobMachine.IsTerminalJob(job.Status) && job.FinishedUtc is not null)
        {
            if (_activeJobId == job.JobId)
            {
                _activeJobId = null;
            }

            return;
        }

        job.Status = UpdateJobMachine.ComputeJobStatus(job.Targets, job.CancelRequested);
        job.FinishedUtc = _time.GetUtcNow();
        await SaveJobAsync(job, cancellationToken);
        if (_activeJobId == job.JobId)
        {
            _activeJobId = null;
        }

        await _live.UpdateJobCompletedAsync(new UpdateJobCompletedEventDto
        {
            JobId = job.JobId,
            Status = job.Status,
            FinishedUtc = job.FinishedUtc.Value,
            ServerVersion = ServerVersion.Current,
            Targets = job.Targets.Select(item => new UpdateJobCompletedTargetDto
            {
                Target = item.Target,
                Stage = item.Stage,
                FromVersion = item.FromVersion,
                ToVersion = item.ToVersion,
                ErrorCode = item.ErrorCode
            }).ToList()
        }, cancellationToken);
    }

    private async Task SetStageAsync(UpdateJobDto job, UpdateJobTargetDto target, string stage, int? percent, string? message, CancellationToken cancellationToken)
    {
        await _jobMutation.WaitAsync(cancellationToken);
        try
        {
            if (UpdateJobMachine.IsTerminalStage(target.Stage) && !UpdateJobMachine.IsTerminalStage(stage))
            {
                return;
            }

            target.Stage = stage;
            target.Percent = percent;
            target.Message = message;
            UpdateJobMachine.Bump(job, target);
            await _jobs.SaveAsync(job, cancellationToken);
        }
        finally
        {
            _jobMutation.Release();
        }

        await PublishProgressAsync(job, target, cancellationToken);
    }

    private async Task FinishTargetAsync(UpdateJobDto job, UpdateJobTargetDto target, string stage, string? error, string? message, CancellationToken cancellationToken)
    {
        await _jobMutation.WaitAsync(cancellationToken);
        try
        {
            target.Stage = stage;
            target.ErrorCode = error;
            target.Message = message;
            target.Percent = stage == "done" ? 100 : target.Percent;
            target.FinishedUtc = _time.GetUtcNow();
            UpdateJobMachine.Bump(job, target);
            await _jobs.SaveAsync(job, cancellationToken);
        }
        finally
        {
            _jobMutation.Release();
        }

        await PublishProgressAsync(job, target, cancellationToken);
    }

    private SerialProgressSink CreateProgressSink(UpdateJobDto job, UpdateJobTargetDto target, string stage, string message, bool throttle)
        => new(percent => PersistProgressAsync(job, target, stage, percent, message), _time, _logger, throttle);

    private async Task PersistProgressAsync(UpdateJobDto job, UpdateJobTargetDto target, string stage, int percent, string message)
    {
        await _jobMutation.WaitAsync(CancellationToken.None);
        try
        {
            if (UpdateJobMachine.IsTerminalStage(target.Stage) || !string.Equals(target.Stage, stage, StringComparison.Ordinal))
            {
                return;
            }

            target.Percent = percent;
            target.Message = message;
            UpdateJobMachine.Bump(job, target);
            await _jobs.SaveAsync(job, CancellationToken.None);
        }
        finally
        {
            _jobMutation.Release();
        }

        await PublishProgressAsync(job, target, CancellationToken.None);
    }

    private async Task SaveJobAsync(UpdateJobDto job, CancellationToken cancellationToken)
    {
        await _jobMutation.WaitAsync(cancellationToken);
        try
        {
            await _jobs.SaveAsync(job, cancellationToken);
        }
        finally
        {
            _jobMutation.Release();
        }
    }

    private bool HelperOwnsJob(UpdateJobDto job, UpdateJobTargetDto? target)
    {
        if (target is null || !IsRestartTarget(target))
        {
            return false;
        }

        if (string.Equals(_options.Value.HelperMode, "simulate", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (UpdateJobMachine.IsTerminalStage(target.Stage))
        {
            return UpdateJobMachine.IsActiveJob(job.Status) && job.HelperExitCode is not null;
        }

        return target.Stage is "installing" or "restarting" or "health-check" or "succeeded"
            || job.HelperStartedUtc is not null
            || job.HelperExitCode is not null;
    }

    private async Task<bool> TryFinalizeAbandonedJobAsync(UpdateJobDto job, CancellationToken cancellationToken)
    {
        if (!UpdateJobMachine.IsActiveJob(job.Status))
        {
            return false;
        }

        var restart = FindRestartTarget(job);
        if (HelperOwnsJob(job, restart))
        {
            return false;
        }

        if (job.Targets.Count > 0 && job.Targets.All(item => UpdateJobMachine.IsTerminalStage(item.Stage)))
        {
            await CompleteJobAsync(job, cancellationToken);
            return true;
        }

        return false;
    }

    private async Task EnsureJobFinalizedAsync(string jobId, CancellationToken cancellationToken)
    {
        try
        {
            var job = await _jobs.LoadAsync(jobId, cancellationToken);
            if (job is null)
            {
                if (_activeJobId == jobId)
                {
                    _activeJobId = null;
                }

                return;
            }

            if (UpdateJobMachine.IsTerminalJob(job.Status))
            {
                if (_activeJobId == job.JobId)
                {
                    _activeJobId = null;
                }

                return;
            }

            var restart = FindRestartTarget(job);
            if (HelperOwnsJob(job, restart) || HelperWatchRunning)
            {
                return;
            }

            foreach (var target in job.Targets.Where(item => !UpdateJobMachine.IsTerminalStage(item.Stage)))
            {
                target.Stage = "failed";
                target.ErrorCode = UpdateCodes.InstallFailed;
                target.Message = "The update job exited before this target finished.";
                target.FinishedUtc = _time.GetUtcNow();
                UpdateJobMachine.Bump(job, target);
            }

            await CompleteJobAsync(job, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not finalize update job {JobId}.", jobId);
            if (_activeJobId == jobId)
            {
                _activeJobId = null;
            }
        }
    }

    private Task PublishProgressAsync(UpdateJobDto job, UpdateJobTargetDto target, CancellationToken cancellationToken)
        => _live.UpdateProgressAsync(new UpdateProgressEventDto
        {
            JobId = job.JobId,
            Target = target.Target,
            Stage = target.Stage,
            Percent = target.Percent,
            Seq = target.Seq,
            TimestampUtc = _time.GetUtcNow(),
            Error = target.ErrorCode is null ? null : new UpdateProgressErrorDto { Code = target.ErrorCode, Message = target.Message ?? target.ErrorCode }
        }, cancellationToken);

    private async Task RaiseRollbackAlertAsync(UpdateJobDto job, UpdateJobTargetDto target, CancellationToken cancellationToken)
    {
        await _live.AlertAsync(new Hydrotronics.Application.Contracts.AlertDto
        {
            Severity = "critical",
            Category = "actuator",
            Key = "updates:rollback-failed:" + job.JobId,
            Message = $"Rollback failed for {target.Target} in job {job.JobId}.",
            CreatedAt = _time.GetUtcNow(),
            Active = true,
            Title = "Update rollback failed",
            Detail = target.Message
        }, cancellationToken);
    }

    private async Task<UpdateSafetySnapshot> ReadSafetyAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var probe = scope.ServiceProvider.GetRequiredService<UpdateSafetyProbe>();
        return await probe.ReadAsync(cancellationToken);
    }

    private bool TimersAreInProcess()
        => string.IsNullOrWhiteSpace(_configuration["TimersService:BaseUrl"]);

    private static bool Wanted(IReadOnlyList<string>? targets, string target)
        => targets is null || targets.Count == 0 || targets.Contains(target, StringComparer.Ordinal);

    private static string? ReadInstalledVersion(string appDir)
    {
        try
        {
            var versionFile = Path.Combine(appDir, ".release-version");
            if (File.Exists(versionFile))
            {
                var text = File.ReadAllText(versionFile).Trim();
                if (text.Length > 0)
                {
                    return UpdateVersions.NormalizeSemver(text) ?? text;
                }
            }

            var info = Path.Combine(appDir, ".release-info.json");
            if (!File.Exists(info))
            {
                info = Path.Combine(appDir, "release-info.json");
            }

            if (File.Exists(info))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(info));
                if (document.RootElement.TryGetProperty("version", out var version))
                {
                    return UpdateVersions.NormalizeSemver(version.GetString()) ?? version.GetString();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return null;
        }

        return null;
    }

    private async Task WriteCacheIndexAsync(InventoryCache cache, CancellationToken cancellationToken)
    {
        await AtomicJson.WriteAsync(_paths.CacheIndexFile, cache, cancellationToken);
    }

    public sealed class InventoryCache
    {
        public DateTimeOffset? LastCheckedUtc { get; set; }
        public bool ServerHasInternet { get; set; }
        public CachedReleaseInfo? ServerApi { get; set; }
        public CachedReleaseInfo? Timers { get; set; }
        public CachedReleaseInfo? Kiosk { get; set; }
    }

    private sealed class SerialProgressSink : IProgress<int>
    {
        private readonly Func<int, Task> _write;
        private readonly TimeProvider _time;
        private readonly ILogger _logger;
        private readonly bool _throttle;
        private readonly object _gate = new();
        private Task _pending = Task.CompletedTask;
        private DateTimeOffset _lastSent = DateTimeOffset.MinValue;
        private int _lastPercent = -1;

        public SerialProgressSink(Func<int, Task> write, TimeProvider time, ILogger logger, bool throttle)
        {
            _write = write;
            _time = time;
            _logger = logger;
            _throttle = throttle;
        }

        public void Report(int percent)
        {
            lock (_gate)
            {
                if (_throttle)
                {
                    var now = _time.GetUtcNow();
                    if (now - _lastSent < TimeSpan.FromSeconds(1) && percent < 100)
                    {
                        return;
                    }

                    _lastSent = now;
                }

                if (percent == _lastPercent)
                {
                    return;
                }

                _lastPercent = percent;
                var previous = _pending;
                _pending = ContinueAsync(previous, percent);
            }
        }

        public async Task FlushAsync()
        {
            Task pending;
            lock (_gate)
            {
                pending = _pending;
            }

            try
            {
                await pending.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Update progress flush failed.");
            }
        }

        private async Task ContinueAsync(Task previous, int percent)
        {
            try
            {
                await previous.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Previous update progress save failed.");
            }

            try
            {
                await _write(percent).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not persist update progress.");
            }
        }
    }
}
