using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hydrotronics.Application.Updates;
using Hydrotronics.Infrastructure.Updates;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Hydrotronics.Tests;

public class UpdateJobStoreConcurrencyTests
{
    [Fact]
    public async Task ConcurrentSaveAsyncOnTheSameJobIdDoesNotThrow()
    {
        var root = Path.Combine(Path.GetTempPath(), $"hydro-job-store-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var paths = new UpdatePaths(Options.Create(new UpdatesOptions { RootPath = root }), root);
            var store = new UpdateJobStore(paths);
            var jobId = "upd-20261223-030924-9c8a";
            var writers = Enumerable.Range(0, 64).Select(async i =>
            {
                var job = new UpdateJobDto
                {
                    JobId = jobId,
                    Kind = "install",
                    Status = "running",
                    CreatedUtc = DateTimeOffset.UtcNow,
                    Seq = i,
                    Targets =
                    [
                        new UpdateJobTargetDto
                        {
                            Target = "server-api",
                            Order = 1,
                            Stage = "downloading",
                            Percent = i,
                            Message = "writer-" + i
                        }
                    ]
                };
                await store.SaveAsync(job, CancellationToken.None);
            });

            var exception = await Record.ExceptionAsync(() => Task.WhenAll(writers));
            Assert.Null(exception);

            var loaded = await store.LoadAsync(jobId, CancellationToken.None);
            Assert.NotNull(loaded);
            Assert.Equal(jobId, loaded!.JobId);
            Assert.Equal("running", loaded.Status);
            Assert.DoesNotContain(Directory.GetFiles(paths.Jobs), file => file.EndsWith(".tmp", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ConcurrentAtomicJsonWritesUseUniqueTempFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), $"hydro-atomic-json-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "upd-20261223-030924-9c8a.json");
        try
        {
            var writers = Enumerable.Range(0, 48).Select(i => AtomicJson.WriteAsync(
                path,
                new UpdateJobDto { JobId = "upd-20261223-030924-9c8a", Status = "running", Seq = i },
                CancellationToken.None));
            var exception = await Record.ExceptionAsync(() => Task.WhenAll(writers));
            Assert.Null(exception);

            var loaded = await AtomicJson.ReadAsync<UpdateJobDto>(path, CancellationToken.None);
            Assert.NotNull(loaded);
            Assert.Equal("upd-20261223-030924-9c8a", loaded!.JobId);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ConcurrentSettingsSavesDoNotCollide()
    {
        var root = Path.Combine(Path.GetTempPath(), $"hydro-settings-store-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var paths = new UpdatePaths(Options.Create(new UpdatesOptions { RootPath = root }), root);
            var store = new UpdateSettingsStore(paths);
            var writers = Enumerable.Range(0, 32).Select(i =>
            {
                var settings = UpdateSettingsValidator.Defaults();
                settings.BusyWaitMaxMinutes = 10 + (i % 20);
                settings.InstallWindow = null;
                return store.SaveAsync(settings, CancellationToken.None);
            });

            var exception = await Record.ExceptionAsync(() => Task.WhenAll(writers));
            Assert.Null(exception);
            var loaded = await store.LoadAsync(CancellationToken.None);
            Assert.InRange(loaded.BusyWaitMaxMinutes, 10, 29);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}

[Collection("api")]
public class UpdateJobFinalizationTests
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    [Fact]
    public async Task TargetExceptionLeavesTheJobTerminalSoRetryAndNewInstallSucceed()
    {
        await using var factory = new SystemdDownloadFailureFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");

        var stored = await client.PutAsJsonAsync("/api/v2/settings/updates", new
        {
            autoCheck = "off",
            installWindow = (object?)null,
            autoInstall = false,
            skipWhileActuatorsBusy = false,
            busyPolicy = "proceed",
            busyWaitMaxMinutes = 1,
            channel = "stable"
        });
        Assert.Equal(HttpStatusCode.OK, stored.StatusCode);

        var install = await client.PostAsJsonAsync("/api/v2/updates/install", new { targets = new[] { "server-api" }, force = true });
        Assert.Equal(HttpStatusCode.Accepted, install.StatusCode);
        var accepted = await install.Content.ReadFromJsonAsync<UpdateInstallAcceptedDto>(Json);
        Assert.NotNull(accepted);

        var job = await WaitForTerminalJobAsync(client, accepted!.JobId);
        Assert.NotEqual("running", job.Status);
        Assert.NotEqual("queued", job.Status);
        Assert.NotNull(job.FinishedUtc);
        Assert.Contains(job.Status, new[] { "failed", "partial", "cancelled", "succeeded" });
        var server = Assert.Single(job.Targets, item => item.Target == "server-api");
        Assert.Equal("failed", server.Stage);

        var retry = await client.PostAsync($"/api/v2/updates/jobs/{job.JobId}/targets/server-api/retry?force=true", null);
        Assert.NotEqual(HttpStatusCode.Conflict, retry.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        var retryAccepted = await retry.Content.ReadFromJsonAsync<UpdateInstallAcceptedDto>(Json);
        Assert.NotNull(retryAccepted);
        var retryJob = await WaitForTerminalJobAsync(client, retryAccepted!.JobId);
        Assert.False(UpdateJobMachine.IsActiveJob(retryJob.Status));

        var second = await client.PostAsJsonAsync("/api/v2/updates/install", new { targets = new[] { "server-api" }, force = true });
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        var secondAccepted = await second.Content.ReadFromJsonAsync<UpdateInstallAcceptedDto>(Json);
        var secondJob = await WaitForTerminalJobAsync(client, secondAccepted!.JobId);
        Assert.False(UpdateJobMachine.IsActiveJob(secondJob.Status));
        Assert.NotNull(secondJob.FinishedUtc);
    }

    [Fact]
    public async Task RecoverAsyncFinalizesARunningJobWhoseTargetsAreAlreadyTerminal()
    {
        await using var factory = new SystemdDownloadFailureFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");

        var store = factory.Services.GetRequiredService<UpdateJobStore>();
        var coordinator = factory.Services.GetRequiredService<UpdateCoordinator>();
        var job = new UpdateJobDto
        {
            JobId = "upd-20261223-030924-9c8a",
            Kind = "install",
            Status = "running",
            Trigger = "manual",
            Force = true,
            CreatedUtc = DateTimeOffset.UtcNow.AddMinutes(-2),
            StartedUtc = DateTimeOffset.UtcNow.AddMinutes(-2),
            FinishedUtc = null,
            ServerRestart = new UpdateServerRestartDto { Expected = true },
            Targets =
            [
                new UpdateJobTargetDto
                {
                    Target = "server-api",
                    Order = 1,
                    Stage = "failed",
                    ErrorCode = UpdateCodes.InstallFailed,
                    Message = "The process cannot access the file because it is being used by another process.",
                    FinishedUtc = DateTimeOffset.UtcNow.AddMinutes(-1)
                }
            ]
        };
        await store.SaveAsync(job, CancellationToken.None);

        await coordinator.RecoverAsync(CancellationToken.None);

        var loaded = await store.LoadAsync(job.JobId, CancellationToken.None);
        Assert.NotNull(loaded);
        Assert.Equal("failed", loaded!.Status);
        Assert.NotNull(loaded.FinishedUtc);
        Assert.Null(coordinator.ActiveJobId);

        var retry = await client.PostAsync($"/api/v2/updates/jobs/{job.JobId}/targets/server-api/retry?force=true", null);
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        var retryAccepted = await retry.Content.ReadFromJsonAsync<UpdateInstallAcceptedDto>(Json);
        Assert.NotNull(retryAccepted);
        var retryJob = await WaitForTerminalJobAsync(client, retryAccepted!.JobId);
        Assert.False(UpdateJobMachine.IsActiveJob(retryJob.Status));
        Assert.NotNull(retryJob.FinishedUtc);
    }

    private static async Task<UpdateJobDto> WaitForTerminalJobAsync(HttpClient client, string jobId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        UpdateJobDto? job = null;
        while (DateTime.UtcNow < deadline)
        {
            job = await client.GetFromJsonAsync<UpdateJobDto>("/api/v2/updates/jobs/" + jobId, Json);
            if (job is not null && UpdateJobMachine.IsTerminalJob(job.Status))
            {
                return job;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"Job {jobId} stayed {(job?.Status ?? "missing")} with finishedUtc={job?.FinishedUtc}.");
    }
}

public sealed class SystemdDownloadFailureFactory : ApiFactory
{
    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Updates:HelperMode"] = "systemd",
            ["Updates:AllowGitHub"] = "true",
            ["Updates:ProbeLan"] = "false"
        }));
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IGitHubReleaseClient>();
            services.AddSingleton<IGitHubReleaseClient, ProgressThenFailGitHubClient>();
            services.RemoveAll<IUpdateHelper>();
            services.AddSingleton<IUpdateHelper, AlwaysAvailableUpdateHelper>();
        });
    }
}

internal sealed class ProgressThenFailGitHubClient : IGitHubReleaseClient
{
    public Task<GitHubRelease?> GetLatestAsync(string repo, CancellationToken cancellationToken)
        => Task.FromResult<GitHubRelease?>(Release());

    public Task<GitHubRelease?> GetByTagAsync(string repo, string tag, CancellationToken cancellationToken)
        => Task.FromResult<GitHubRelease?>(Release());

    public async Task DownloadAsync(string url, string destination, IProgress<int>? percent, CancellationToken cancellationToken)
    {
        for (var value = 0; value <= 100; value++)
        {
            percent?.Report(value);
        }

        await Task.Delay(25, cancellationToken);
        throw new IOException("The process cannot access the file '/var/lib/hydrotronics/updates/jobs/upd-20261223-030924-9c8a.json.tmp' because it is being used by another process.");
    }

    public Task<string> GetStringAsync(string url, CancellationToken cancellationToken)
        => Task.FromResult("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  hydrotronics-api-linux-arm64.tar.gz");

    public Task<bool> CanReachAsync(CancellationToken cancellationToken) => Task.FromResult(true);

    private static GitHubRelease Release() => new()
    {
        Tag = "v9.9.9",
        Name = "test",
        Assets =
        {
            new GitHubAsset
            {
                Name = "hydrotronics-api-linux-arm64.tar.gz",
                Size = 2048,
                DownloadUrl = "https://example.test/hydrotronics-api-linux-arm64.tar.gz"
            },
            new GitHubAsset
            {
                Name = "hydrotronics-api-linux-arm64.tar.gz.sha256",
                Size = 80,
                DownloadUrl = "https://example.test/hydrotronics-api-linux-arm64.tar.gz.sha256"
            }
        }
    };
}

internal sealed class AlwaysAvailableUpdateHelper : IUpdateHelper
{
    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);

    public Task StartServerUpdateAsync(string jobId, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task InstallTimersAsync(string tag, bool force, CancellationToken cancellationToken) => Task.CompletedTask;
}
