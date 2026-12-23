using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hydrotronics.Application.Updates;

namespace Hydrotronics.Tests;

public class UpdateJobMachineTests
{
    [Fact]
    public void PartialWhenOneTargetDoneAndAnotherFailed()
    {
        var status = UpdateJobMachine.ComputeJobStatus(
        [
            new UpdateJobTargetDto { Target = "kiosk", Stage = "done" },
            new UpdateJobTargetDto { Target = "server-api", Stage = "failed" }
        ], cancelRequested: false);
        Assert.Equal("partial", status);
    }

    [Fact]
    public void CancelledWhenEveryQueuedTargetWasSkipped()
    {
        var status = UpdateJobMachine.ComputeJobStatus(
        [
            new UpdateJobTargetDto { Target = "kiosk", Stage = "skipped", ErrorCode = UpdateCodes.Cancelled },
            new UpdateJobTargetDto { Target = "server-api", Stage = "skipped", ErrorCode = UpdateCodes.Cancelled }
        ], cancelRequested: true);
        Assert.Equal("cancelled", status);
    }

    [Fact]
    public void CancelIsRejectedOnceServerApiHasStarted()
    {
        var job = new UpdateJobDto
        {
            Status = "running",
            Targets =
            [
                new UpdateJobTargetDto { Target = "server-api", Stage = "restarting" }
            ]
        };
        Assert.False(UpdateJobMachine.CanCancel(job));
    }

    [Fact]
    public void RetryRejectsADoneTargetUnlessForced()
    {
        var done = new UpdateJobTargetDto { Target = "kiosk", Stage = "done" };
        Assert.False(UpdateJobMachine.CanRetry(done, force: false));
        Assert.True(UpdateJobMachine.CanRetry(done, force: true));
        Assert.True(UpdateJobMachine.CanRetry(new UpdateJobTargetDto { Stage = "failed" }, force: false));
    }

    [Fact]
    public void JobIdsMatchTheHelperUnitPattern()
    {
        var id = UpdateJobMachine.NewJobId(new DateTimeOffset(2026, 12, 23, 2, 6, 12, TimeSpan.Zero), "7f3a");
        Assert.Equal("upd-20261223-020612-7f3a", id);
        Assert.True(UpdateTargets.IsValidJobId(id));
        Assert.False(UpdateTargets.IsValidJobId("upd-bad"));
    }

    [Fact]
    public void InstallOrderPutsEspThenKioskThenTimersThenServer()
    {
        var ordered = UpdateTargets.SortForInstall(["server-api", "kiosk", "relay-esp:051f0260-4bf9-41ad-b032-70f1bdf872fb", "timers-service"]);
        Assert.Equal(
            ["relay-esp:051f0260-4bf9-41ad-b032-70f1bdf872fb", "kiosk", "timers-service", "server-api"],
            ordered);
    }
}

public class UpdateSettingsValidatorTests
{
    [Fact]
    public void DefaultsMatchTheContract()
    {
        var settings = UpdateSettingsValidator.Defaults();
        Assert.Equal("daily", settings.AutoCheck);
        Assert.Equal("wait", settings.BusyPolicy);
        Assert.Equal(30, settings.BusyWaitMaxMinutes);
        Assert.Equal("stable", settings.Channel);
        Assert.Equal("02:00", settings.InstallWindow!.Start);
        Assert.Equal("America/Chicago", settings.InstallWindow.TimeZone);
    }

    [Fact]
    public void RejectsUnknownChannelAndBusyPolicy()
    {
        var badChannel = UpdateSettingsValidator.Defaults();
        badChannel.Channel = "beta";
        var channel = Assert.Throws<UpdateProblemException>(() => UpdateSettingsValidator.Validate(badChannel));
        Assert.Equal(UpdateCodes.InvalidSettings, channel.Code);
        Assert.Equal(400, channel.Status);

        var badPolicy = UpdateSettingsValidator.Defaults();
        badPolicy.BusyPolicy = "later";
        var policy = Assert.Throws<UpdateProblemException>(() => UpdateSettingsValidator.Validate(badPolicy));
        Assert.Equal(UpdateCodes.InvalidSettings, policy.Code);
    }

    [Fact]
    public void OvernightWindowCrossesMidnight()
    {
        var settings = UpdateSettingsValidator.Validate(new UpdateSettingsDto
        {
            AutoCheck = "daily",
            InstallWindow = new UpdateInstallWindowDto { Start = "22:00", End = "04:00", TimeZone = "UTC" },
            BusyPolicy = "wait",
            BusyWaitMaxMinutes = 30,
            Channel = "stable"
        });
        Assert.True(UpdateSettingsValidator.IsInsideWindow(settings, new DateTimeOffset(2026, 12, 23, 23, 0, 0, TimeSpan.Zero)));
        Assert.True(UpdateSettingsValidator.IsInsideWindow(settings, new DateTimeOffset(2026, 12, 23, 3, 0, 0, TimeSpan.Zero)));
        Assert.False(UpdateSettingsValidator.IsInsideWindow(settings, new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void NullWindowMeansAnyTime()
    {
        var settings = UpdateSettingsValidator.Defaults();
        settings.InstallWindow = null;
        Assert.True(UpdateSettingsValidator.IsInsideWindow(settings, DateTimeOffset.UtcNow));
    }
}

public class UpdateErrorCodeTests
{
    [Theory]
    [InlineData(UpdateCodes.JobInProgress, 409)]
    [InlineData(UpdateCodes.OtaUnsupported, 422)]
    [InlineData(UpdateCodes.ClientManaged, 400)]
    [InlineData(UpdateCodes.InvalidSettings, 400)]
    [InlineData(UpdateCodes.NothingToInstall, 400)]
    [InlineData(UpdateCodes.OutsideWindow, 409)]
    [InlineData(UpdateCodes.BusyActuators, 409)]
    [InlineData(UpdateCodes.HelperUnavailable, 503)]
    public void HttpStatusMatchesTheContract(string code, int status)
        => Assert.Equal(status, UpdateCodes.HttpStatus(code));
}

[Collection("api")]
public class UpdatesApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;
    private readonly HttpClient _client;
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    public UpdatesApiTests(ApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
        _client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
    }

    [Fact]
    public async Task InventoryRequiresApiKeyAndListsPhase1Targets()
    {
        using var bare = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await bare.GetAsync("/api/v2/updates")).StatusCode);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v2/updates");
        request.Headers.Add("X-Api-Key", "test-key");
        request.Headers.Add("X-Client-Version", "1.0.0");
        request.Headers.Add("X-Client-Id", "desktop");
        var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var inventory = await response.Content.ReadFromJsonAsync<UpdateInventoryDto>(Json);
        Assert.NotNull(inventory);
        Assert.Contains(inventory!.Targets, item => item.Target == "server-api" && item.ManagedByServer);
        var timers = Assert.Single(inventory.Targets, item => item.Target == "timers-service");
        var server = Assert.Single(inventory.Targets, item => item.Target == "server-api");
        Assert.Equal(server.CurrentVersion, timers.CurrentVersion);
        Assert.Contains(inventory.Targets, item => item.Target == "kiosk");
        Assert.Contains(inventory.Targets, item => item.Target == "camera" && item.BlockedReason == UpdateCodes.NoReleaseSource);
        Assert.Contains(inventory.Targets, item => item.Target.StartsWith("relay-esp:", StringComparison.Ordinal) && item.BlockedReason == UpdateCodes.OtaUnsupported);
        Assert.Contains(inventory.Targets, item => item.Target.StartsWith("sensor-esp:", StringComparison.Ordinal) && item.BlockedReason == UpdateCodes.OtaUnsupported);
        var desktop = Assert.Single(inventory.Targets, item => item.Target == "desktop");
        Assert.Equal("1.0.0", desktop.CurrentVersion);
        Assert.False(desktop.ManagedByServer);
        Assert.Contains(inventory.Targets, item => item.ReleasedUtc is null || item.ReleaseNotes is not null || item.AvailableVersion is null);
    }

    [Fact]
    public async Task DesktopInstallIsClientManagedAndEspInstallIsUnsupported()
    {
        var desktop = await _client.PostAsJsonAsync("/api/v2/updates/install", new { targets = new[] { "desktop" }, force = false });
        Assert.Equal(HttpStatusCode.BadRequest, desktop.StatusCode);
        Assert.Equal(UpdateCodes.ClientManaged, await CodeAsync(desktop));

        var inventory = await _client.GetFromJsonAsync<UpdateInventoryDto>("/api/v2/updates", Json);
        var relay = inventory!.Targets.First(item => item.Target.StartsWith("relay-esp:", StringComparison.Ordinal)).Target;
        var ota = await _client.PostAsJsonAsync("/api/v2/updates/install", new { targets = new[] { relay }, force = false });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, ota.StatusCode);
        Assert.Equal(UpdateCodes.OtaUnsupported, await CodeAsync(ota));

        var camera = await _client.PostAsJsonAsync("/api/v2/updates/install", new { targets = new[] { "camera" }, force = false });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, camera.StatusCode);
        Assert.Equal(UpdateCodes.OtaUnsupported, await CodeAsync(camera));
    }

    [Fact]
    public async Task UnknownTargetAndMissingJobUseStableCodes()
    {
        var unknown = await _client.PostAsJsonAsync("/api/v2/updates/install", new { targets = new[] { "not-a-target" }, force = true });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Equal(UpdateCodes.UnknownTarget, await CodeAsync(unknown));

        var missing = await _client.GetAsync("/api/v2/updates/jobs/upd-20261223-020612-7f3a");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(UpdateCodes.JobNotFound, await CodeAsync(missing));
    }

    [Fact]
    public async Task SettingsAreOnTheGenericRouteAndRejectBadValues()
    {
        var snapshot = await _client.GetFromJsonAsync<JsonElement>("/api/v2/settings");
        Assert.True(snapshot.TryGetProperty("updates", out var updates));
        Assert.Equal("daily", updates.GetProperty("autoCheck").GetString());
        Assert.Equal("Hydrotronics", snapshot.GetProperty("general").GetProperty("siteName").GetString());

        var invalid = await _client.PutAsJsonAsync("/api/v2/settings/updates", new
        {
            autoCheck = "daily",
            installWindow = new { start = "02:00", end = "04:00", timeZone = "America/Chicago" },
            autoInstall = false,
            skipWhileActuatorsBusy = true,
            busyPolicy = "wait",
            busyWaitMaxMinutes = 30,
            channel = "beta"
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(UpdateCodes.InvalidSettings, await CodeAsync(invalid));

        var stored = await _client.PutAsJsonAsync("/api/v2/settings/updates", new
        {
            autoCheck = "off",
            installWindow = (object?)null,
            autoInstall = false,
            skipWhileActuatorsBusy = true,
            busyPolicy = "wait",
            busyWaitMaxMinutes = 15,
            channel = "stable"
        });
        Assert.Equal(HttpStatusCode.OK, stored.StatusCode);
        var body = await stored.Content.ReadFromJsonAsync<UpdateSettingsDto>(Json);
        Assert.Equal("off", body!.AutoCheck);
        Assert.Null(body.InstallWindow);
        Assert.Equal(15, body.BusyWaitMaxMinutes);
    }

    [Fact]
    public async Task OutsideWindowBlocksManualInstallUnlessForced()
    {
        var stored = await _client.PutAsJsonAsync("/api/v2/settings/updates", new
        {
            autoCheck = "off",
            installWindow = new { start = "00:00", end = "00:01", timeZone = "UTC" },
            autoInstall = false,
            skipWhileActuatorsBusy = false,
            busyPolicy = "proceed",
            busyWaitMaxMinutes = 30,
            channel = "stable"
        });
        Assert.Equal(HttpStatusCode.OK, stored.StatusCode);

        var blocked = await _client.PostAsJsonAsync("/api/v2/updates/install", new { targets = new[] { "server-api" }, force = false });
        if (DateTime.UtcNow.TimeOfDay > TimeSpan.FromMinutes(1))
        {
            Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
            Assert.Equal(UpdateCodes.OutsideWindow, await CodeAsync(blocked));
        }
    }

    [Fact]
    public async Task V2IntervalPulseIsTreatedAsBusyWhenPolicyIsSkip()
    {
        await _client.PutAsJsonAsync("/api/v2/settings/updates", new
        {
            autoCheck = "off",
            installWindow = (object?)null,
            autoInstall = false,
            skipWhileActuatorsBusy = true,
            busyPolicy = "skip",
            busyWaitMaxMinutes = 30,
            channel = "stable"
        });

        var created = await _client.PostAsJsonAsync("/api/v2/timers/rules", new
        {
            deviceKind = "pump",
            name = "Busy pulse",
            enabled = true,
            priority = 1,
            mode = "Interval",
            onSeconds = 30,
            offSeconds = 30
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var install = await _client.PostAsJsonAsync("/api/v2/updates/install", new { targets = new[] { "server-api" }, force = false });
        Assert.Equal(HttpStatusCode.Conflict, install.StatusCode);
        Assert.Equal(UpdateCodes.BusyActuators, await CodeAsync(install));
    }

    [Fact]
    public async Task SwaggerDocumentsUpdatesRoutes()
    {
        using var bare = _factory.CreateClient();
        using var document = JsonDocument.Parse(await bare.GetStringAsync("/swagger/v1/swagger.json"));
        var paths = document.RootElement.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/v2/updates", out _));
        Assert.True(paths.TryGetProperty("/api/v2/updates/check", out _));
        Assert.True(paths.TryGetProperty("/api/v2/updates/install", out _));
        Assert.True(paths.TryGetProperty("/api/v2/updates/jobs/{id}", out _));
        Assert.True(paths.TryGetProperty("/api/v2/updates/jobs", out _));
        Assert.True(paths.TryGetProperty("/api/v2/updates/jobs/{id}/cancel", out _));
        Assert.True(paths.TryGetProperty("/api/v2/settings/updates", out _));
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }
}
