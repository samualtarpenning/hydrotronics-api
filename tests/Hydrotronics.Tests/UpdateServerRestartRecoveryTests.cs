using System.Net.Http.Json;
using System.Text.Json;
using Hydrotronics.Application.Updates;
using Hydrotronics.Infrastructure.Updates;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hydrotronics.Tests;

[Collection("api")]
public class UpdateServerRestartRecoveryTests
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    [Fact]
    public async Task RecoverAsyncSucceedsWhenHelperAlreadyWroteHealthCheckAndExitZero()
    {
        await using var factory = new SystemdHelperRecoveryFactory();
        var job = StuckHealthCheckJob("upd-20261223-033151-c894", helperExitCode: 0, stage: "health-check");
        factory.WriteJob(job);

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");

        var loaded = await WaitForTerminalJobAsync(client, job.JobId);
        Assert.Equal("succeeded", loaded.Status);
        Assert.NotNull(loaded.FinishedUtc);
        Assert.NotNull(loaded.ServerRestart.BackOnlineUtc);
        var server = Assert.Single(loaded.Targets, item => item.Target == "server-api");
        Assert.Equal("done", server.Stage);
        Assert.Equal(100, server.Percent);
        Assert.Equal("Updated successfully", server.Message);
        Assert.NotNull(server.FinishedUtc);

        var inventory = await client.GetFromJsonAsync<UpdateInventoryDto>("/api/v2/updates", Json);
        Assert.Null(inventory!.ActiveJobId);
    }

    [Fact]
    public async Task RecoverAsyncSucceedsWhenNewHelperWroteSucceededAndExitZero()
    {
        await using var factory = new SystemdHelperRecoveryFactory();
        var job = StuckHealthCheckJob("upd-20261223-033152-a101", helperExitCode: 0, stage: "succeeded");
        factory.WriteJob(job);

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");

        var loaded = await WaitForTerminalJobAsync(client, job.JobId);
        Assert.Equal("succeeded", loaded.Status);
        Assert.Equal("done", Assert.Single(loaded.Targets).Stage);
        Assert.NotNull(loaded.ServerRestart.BackOnlineUtc);
    }

    [Fact]
    public async Task WatcherPicksUpHelperExitZeroWrittenAfterStartup()
    {
        await using var factory = new SystemdHelperRecoveryFactory();
        var job = StuckHealthCheckJob("upd-20261223-033153-b202", helperExitCode: null, stage: "restarting");
        factory.WriteJob(job);

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");

        var running = await client.GetFromJsonAsync<UpdateJobDto>("/api/v2/updates/jobs/" + job.JobId, Json);
        Assert.Equal("running", running!.Status);
        Assert.Null(running.HelperExitCode);

        await Task.Delay(1000);
        job.HelperExitCode = 0;
        job.HelperOutputTail = "ok";
        job.Targets[0].Stage = "health-check";
        job.Targets[0].Message = "hydrotronics-update finished with exit 0";
        factory.WriteJob(job);

        var loaded = await WaitForTerminalJobAsync(client, job.JobId);
        Assert.Equal("succeeded", loaded.Status);
        Assert.Equal("done", Assert.Single(loaded.Targets).Stage);
        Assert.Equal(100, loaded.Targets[0].Percent);
        Assert.NotNull(loaded.ServerRestart.BackOnlineUtc);
        Assert.NotNull(loaded.FinishedUtc);
    }

    [Fact]
    public async Task WatcherFailsTheJobWhenHelperWritesNonZeroExit()
    {
        await using var factory = new SystemdHelperRecoveryFactory();
        var job = StuckHealthCheckJob("upd-20261223-033154-c303", helperExitCode: null, stage: "restarting");
        factory.WriteJob(job);

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");

        await Task.Delay(400);
        job.HelperExitCode = 1;
        job.Targets[0].Stage = "health-check";
        job.Targets[0].Message = "hydrotronics-update finished with exit 1";
        factory.WriteJob(job);

        var loaded = await WaitForTerminalJobAsync(client, job.JobId);
        Assert.Equal("failed", loaded.Status);
        var server = Assert.Single(loaded.Targets);
        Assert.Equal("failed", server.Stage);
        Assert.Equal(UpdateCodes.InstallFailed, server.ErrorCode);
        Assert.NotNull(loaded.FinishedUtc);
    }

    [Fact]
    public async Task GetJobReconcilesAHelperOverwriteThatRestoredHealthCheck()
    {
        await using var factory = new SystemdHelperRecoveryFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");

        var job = StuckHealthCheckJob("upd-20261223-033155-d404", helperExitCode: 0, stage: "health-check");
        factory.WriteJob(job);

        var first = await WaitForTerminalJobAsync(client, job.JobId);
        Assert.Equal("succeeded", first.Status);

        factory.WriteJob(StuckHealthCheckJob(job.JobId, helperExitCode: 0, stage: "health-check"));
        var reconciled = await client.GetFromJsonAsync<UpdateJobDto>("/api/v2/updates/jobs/" + job.JobId, Json);
        Assert.Equal("succeeded", reconciled!.Status);
        Assert.Equal("done", Assert.Single(reconciled.Targets).Stage);
        Assert.NotNull(reconciled.ServerRestart.BackOnlineUtc);

        var inventory = await client.GetFromJsonAsync<UpdateInventoryDto>("/api/v2/updates", Json);
        Assert.Null(inventory!.ActiveJobId);
    }

    [Fact]
    public async Task RecoverAsyncContinuesQueuedTargetsAfterHelperSuccess()
    {
        await using var factory = new SystemdHelperRecoveryFactory();
        var job = StuckHealthCheckJob("upd-20261223-033156-e505", helperExitCode: 0, stage: "health-check");
        job.Targets.Add(new UpdateJobTargetDto
        {
            Target = "camera",
            Order = 2,
            Stage = "queued",
            FromVersion = null,
            ToVersion = null
        });
        factory.WriteJob(job);

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");

        var loaded = await WaitForTerminalJobAsync(client, job.JobId);
        Assert.Equal("done", loaded.Targets.Single(item => item.Target == "server-api").Stage);
        var camera = loaded.Targets.Single(item => item.Target == "camera");
        Assert.Equal("skipped", camera.Stage);
        Assert.Equal(UpdateCodes.OtaUnsupported, camera.ErrorCode);
        Assert.Equal("partial", loaded.Status);
        Assert.NotNull(loaded.ServerRestart.BackOnlineUtc);
    }

    [Fact]
    public async Task StopAsyncWhileWatcherIsRunningDoesNotRaceDirectoryCleanup()
    {
        var factory = new SystemdHelperRecoveryFactory(watchTimeoutSeconds: 90);
        var job = StuckHealthCheckJob("upd-20261223-033157-f606", helperExitCode: null, stage: "restarting");
        factory.WriteJob(job);

        using (var client = factory.CreateClient())
        {
            client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
            var running = await client.GetFromJsonAsync<UpdateJobDto>("/api/v2/updates/jobs/" + job.JobId, Json);
            Assert.Equal("running", running!.Status);
        }

        var exception = Record.Exception(() => factory.Dispose());
        Assert.Null(exception);
        Assert.False(Directory.Exists(factory.UpdatesRoot));
    }

    private static UpdateJobDto StuckHealthCheckJob(string jobId, int? helperExitCode, string stage) => new()
    {
        JobId = jobId,
        Kind = "install",
        Status = "running",
        Trigger = "manual",
        Force = true,
        CreatedUtc = DateTimeOffset.UtcNow.AddMinutes(-2),
        StartedUtc = DateTimeOffset.UtcNow.AddMinutes(-2),
        HelperStartedUtc = DateTimeOffset.UtcNow.AddMinutes(-1),
        HelperExitCode = helperExitCode,
        ServerRestart = new UpdateServerRestartDto
        {
            Expected = true,
            StartedUtc = DateTimeOffset.UtcNow.AddMinutes(-1)
        },
        Targets =
        [
            new UpdateJobTargetDto
            {
                Target = "server-api",
                Order = 1,
                FromVersion = "v1.0.0",
                ToVersion = "v9.9.9",
                Stage = stage,
                Message = helperExitCode is null ? "Starting the root updater helper." : "hydrotronics-update finished with exit " + helperExitCode,
                StartedUtc = DateTimeOffset.UtcNow.AddMinutes(-1)
            }
        ]
    };

    private static async Task<UpdateJobDto> WaitForTerminalJobAsync(HttpClient client, string jobId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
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

        throw new TimeoutException($"Job {jobId} stayed {(job?.Status ?? "missing")} stage={job?.Targets.FirstOrDefault()?.Stage} helperExitCode={job?.HelperExitCode}.");
    }
}

public sealed class SystemdHelperRecoveryFactory : ApiFactory
{
    public SystemdHelperRecoveryFactory(int watchTimeoutSeconds = 8)
    {
        WatchTimeoutSeconds = watchTimeoutSeconds;
        UpdatesRoot = Path.Combine(Path.GetTempPath(), $"hydro-restart-recovery-{Guid.NewGuid():N}");
        ServerAppDir = Path.Combine(Path.GetTempPath(), $"hydro-server-app-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(UpdatesRoot, "jobs"));
        Directory.CreateDirectory(ServerAppDir);
        File.WriteAllText(Path.Combine(ServerAppDir, ".release-version"), "v1.0.1");
    }

    public string UpdatesRoot { get; }
    public string ServerAppDir { get; }
    public int WatchTimeoutSeconds { get; }

    public void WriteJob(UpdateJobDto job)
    {
        var path = Path.Combine(UpdatesRoot, "jobs", job.JobId + ".json");
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(job, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        }));
        File.Move(temp, path, overwrite: true);
    }

    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Updates:RootPath"] = UpdatesRoot,
            ["Updates:HelperMode"] = "systemd",
            ["Updates:AllowGitHub"] = "false",
            ["Updates:ProbeLan"] = "false",
            ["Updates:ServerAppDir"] = ServerAppDir,
            ["Updates:HelperWatchTimeoutSeconds"] = WatchTimeoutSeconds.ToString(),
            ["Updates:HelperWatchPollMilliseconds"] = "100"
        }));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        TryDelete(UpdatesRoot);
        TryDelete(ServerAppDir);
    }

    private static void TryDelete(string path)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }

                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }

        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
