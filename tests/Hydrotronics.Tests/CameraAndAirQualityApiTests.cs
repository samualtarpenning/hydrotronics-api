using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Hydrotronics.Application.Contracts;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Camera;
using Hydrotronics.Infrastructure.Persistence;
using Microsoft.Extensions.Hosting;
using Hydrotronics.Infrastructure.Seed;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hydrotronics.Tests;

[Collection("api")]
public class CameraAndAirQualityApiTests
{
    [Fact]
    public async Task ConfigRedactsCredentialsAndStreamIsUnavailableWhenDisabled()
    {
        using var factory = new CameraFactory { Username = "cam-user", Password = "cam-secret" };
        var client = Authed(factory);
        var json = await client.GetStringAsync("/api/camera/config");
        Assert.DoesNotContain("cam-user", json, StringComparison.Ordinal);
        Assert.DoesNotContain("cam-secret", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Username", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Password", json, StringComparison.OrdinalIgnoreCase);
        using var document = JsonDocument.Parse(json);
        Assert.Equal("/api/camera/stream", document.RootElement.GetProperty("proxyStreamUrl").GetString());

        using var disabled = new ApiFactory();
        var disabledClient = Authed(disabled);
        var stream = await disabledClient.GetAsync("/api/camera/stream");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, stream.StatusCode);
        var body = await stream.Content.ReadFromJsonAsync<CameraUnavailableDto>();
        Assert.Contains("not configured", body!.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SnapshotPersistsJpegOnDiskAndSqliteAndServesFilteredStills()
    {
        using var factory = new CameraFactory();
        var client = Authed(factory);
        await PushClimate(factory);

        var created = await client.PostAsync("/api/camera/snapshot", null);
        created.EnsureSuccessStatusCode();
        var still = await created.Content.ReadFromJsonAsync<CameraStillDto>();
        Assert.NotNull(still);
        Assert.Equal("manual", still!.Slot);
        Assert.Equal($"/api/camera/stills/{still.Id}/image", still.ImageUrl);
        Assert.Equal(22.5, still.TempC);
        Assert.Equal(61, still.HumidityPct);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
            var row = await db.CameraStills.SingleAsync();
            Assert.Equal(still.Id, row.Id);
            Assert.True(row.SizeBytes > 0);
            var full = Path.Combine(factory.StillsDirectory, row.RelativePath);
            Assert.True(File.Exists(full));
            Assert.Equal(row.SizeBytes, new FileInfo(full).Length);
        }

        var listed = await client.GetFromJsonAsync<List<CameraStillDto>>("/api/camera/stills?slot=manual&limit=10");
        Assert.Single(listed!);
        var morning = await client.GetFromJsonAsync<List<CameraStillDto>>("/api/camera/stills?slot=morning");
        Assert.Empty(morning!);

        var image = await client.GetAsync(still.ImageUrl);
        Assert.Equal(HttpStatusCode.OK, image.StatusCode);
        Assert.Equal("image/jpeg", image.Content.Headers.ContentType?.MediaType);
        var cache = image.Headers.CacheControl?.ToString() ?? "";
        Assert.Contains("private", cache, StringComparison.Ordinal);
        Assert.Contains("max-age=86400", cache, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(image.Headers.ETag?.Tag));
        var bytes = await image.Content.ReadAsByteArrayAsync();
        Assert.Equal(TinyJpeg.Bytes, bytes);
    }

    [Fact]
    public async Task TimelapseReturnsMp4WhenFfmpegIsPresent()
    {
        using var factory = new CameraFactory();
        var client = Authed(factory);
        (await client.PostAsync("/api/camera/snapshot", null)).EnsureSuccessStatusCode();
        var export = await client.GetAsync("/api/camera/timelapse/export?fps=8");
        if (export.StatusCode == HttpStatusCode.NotImplemented)
        {
            var missing = await export.Content.ReadFromJsonAsync<CameraUnavailableDto>();
            Assert.Contains("ffmpeg", missing!.Message, StringComparison.OrdinalIgnoreCase);
            return;
        }

        export.EnsureSuccessStatusCode();
        Assert.Equal("video/mp4", export.Content.Headers.ContentType?.MediaType);
        Assert.True((await export.Content.ReadAsByteArrayAsync()).Length > 0);
    }

    [Fact]
    public async Task TimelapseReturns501WhenFfmpegIsMissing()
    {
        using var factory = new CameraFactory { FfmpegPath = null, HideFfmpeg = true };
        var client = Authed(factory);
        (await client.PostAsync("/api/camera/snapshot", null)).EnsureSuccessStatusCode();
        var export = await client.GetAsync("/api/camera/timelapse/export?fps=8");
        Assert.Equal(HttpStatusCode.NotImplemented, export.StatusCode);
        var body = await export.Content.ReadFromJsonAsync<CameraUnavailableDto>();
        Assert.Contains("ffmpeg", body!.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AirQualityReadingsExposeSmoothedAdvisoryFieldsWithoutChangingRawValue()
    {
        var start = DateTimeOffset.Parse("2026-06-15T00:00:00Z");
        var clock = new ManualTimeProvider(start);
        var gateway = new ScriptedGateway();
        var notifier = new FlakyNotifier();
        using var factory = new PollFactory(clock, gateway, notifier);
        var client = Authed(factory);

        for (var i = 0; i <= 24; i++)
        {
            clock.UtcNow = start.AddHours(i);
            await PushAir(client, 200 + (i % 3));
        }

        clock.UtcNow = start.AddHours(24);
        await PushAir(client, 200);
        var current = await client.GetFromJsonAsync<List<ReadingDto>>("/api/readings/current") ?? [];
        var air = Assert.Single(current, item => item.Metric == "airQuality");
        Assert.Equal(200, air.Value);
        Assert.NotNull(air.SmoothedValue);
        Assert.NotNull(air.Baseline24h);
        Assert.NotNull(air.PercentOfBaseline);
        Assert.Equal("Normal", air.AdvisoryState);

        var dashboard = await client.GetFromJsonAsync<DashboardDto>("/api/dashboard");
        var dashAir = Assert.Single(dashboard!.Readings, item => item.Metric == "airQuality");
        Assert.Equal(air.SmoothedValue, dashAir.SmoothedValue);
        Assert.DoesNotContain(dashboard.ActiveAlerts, alert => alert.Category == "crop" && (alert.ParameterKey ?? "").Contains("air", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(notifier.DeliveredReadings.SelectMany(batch => batch), item => item.Metric == "airQuality" && item.AdvisoryState is not null);
    }

    private static HttpClient Authed(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        return client;
    }

    private static async Task PushClimate(CameraFactory factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Device-Key", "sim-sensor-key");
        var response = await client.PostAsJsonAsync($"/api/devices/{DemoIds.SensorDevice}/readings", new
        {
            readings = new object[]
            {
                new { metric = "temperature", value = 22.5, unit = "C" },
                new { metric = "humidity", value = 61, unit = "%" },
                new { metric = "ph", value = 6.1, unit = "pH" }
            }
        });
        response.EnsureSuccessStatusCode();
    }

    private static async Task PushAir(HttpClient api, double value)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/devices/{DemoIds.SensorDevice}/readings")
        {
            Content = JsonContent.Create(new { readings = new[] { new { metric = "air_quality", value, unit = "counts" } } })
        };
        request.Headers.Add("X-Device-Key", "sim-sensor-key");
        var response = await api.SendAsync(request);
        response.EnsureSuccessStatusCode();
    }
}

internal sealed class CameraFactory : WebApplicationFactory<Program>
{
    private readonly string _database = Path.Combine(Path.GetTempPath(), $"hydro-cam-{Guid.NewGuid():N}.db");
    private readonly string _timersDatabase = Path.Combine(Path.GetTempPath(), $"hydro-cam-timers-{Guid.NewGuid():N}.db");
    public string StillsDirectory { get; } = Path.Combine(Path.GetTempPath(), $"hydro-cam-stills-{Guid.NewGuid():N}");
    public string? Username { get; init; }
    public string? Password { get; init; }
    public string? FfmpegPath { get; init; } = "/usr/bin/ffmpeg";
    public bool HideFfmpeg { get; init; }

    public CameraFactory()
    {
        Environment.SetEnvironmentVariable("ConnectionStrings__Hydrotronics", $"Data Source={_database}");
        Environment.SetEnvironmentVariable("Hydrotronics__LoopEnabled", "false");
        Environment.SetEnvironmentVariable("Hydrotronics__Mode", "Simulated");
        Environment.SetEnvironmentVariable("Hydrotronics__SeedDemo", "true");
        Environment.SetEnvironmentVariable("HostMetrics__Source", "Push");
        Environment.SetEnvironmentVariable("Auth__ApiKey", "test-key");
        Environment.SetEnvironmentVariable("Hydrotronics__TimeTrust", "trusted");
        Environment.SetEnvironmentVariable("Hydrotronics__TimeHelperPath", TestClock.AbsentHelperPath);
        Environment.SetEnvironmentVariable("Camera__Enabled", "true");
        Environment.SetEnvironmentVariable("Camera__StillsDirectory", StillsDirectory);
        Environment.SetEnvironmentVariable("Camera__SnapshotUrl", "http://camera.test/snapshot.jpg");
        Environment.SetEnvironmentVariable("Camera__UpstreamStreamUrl", "http://camera.test/stream");
        Environment.SetEnvironmentVariable("Camera__LocalStreamUrl", "http://192.168.1.135:8888/tent/");
        if (!string.IsNullOrWhiteSpace(Username))
        {
            Environment.SetEnvironmentVariable("Camera__Username", Username);
            Environment.SetEnvironmentVariable("Camera__Password", Password);
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Hydrotronics", $"Data Source={_database}");
        builder.UseSetting("TimersService:BaseUrl", "");
        builder.UseSetting("TimersService:DatabasePath", _timersDatabase);
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Hydrotronics"] = $"Data Source={_database}",
            ["Hydrotronics:LoopEnabled"] = "false",
            ["Hydrotronics:Mode"] = "Simulated",
            ["Hydrotronics:SeedDemo"] = "true",
            ["HostMetrics:Source"] = "Push",
            ["Auth:ApiKey"] = "test-key",
            ["Hydrotronics:TimeTrust"] = "trusted",
            ["Hydrotronics:TimeHelperPath"] = TestClock.AbsentHelperPath,
            ["TimersService:BaseUrl"] = "",
            ["TimersService:DatabasePath"] = _timersDatabase,
            ["Camera:Enabled"] = "true",
            ["Camera:StillsDirectory"] = StillsDirectory,
            ["Camera:SnapshotUrl"] = "http://camera.test/snapshot.jpg",
            ["Camera:UpstreamStreamUrl"] = "http://camera.test/stream",
            ["Camera:LocalStreamUrl"] = "http://192.168.1.135:8888/tent/",
            ["Camera:Username"] = Username,
            ["Camera:Password"] = Password
        }));
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ICameraFrameSource>();
            services.AddSingleton<ICameraFrameSource, FakeFrameSource>();
            if (HideFfmpeg)
            {
                services.RemoveAll<IFfmpegLocator>();
                services.AddSingleton<IFfmpegLocator>(new FixedFfmpegLocator(null));
            }

            foreach (var hosted in services.Where(item => item.ImplementationType == typeof(CameraCaptureWorker)).ToList())
            {
                services.Remove(hosted);
            }
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        foreach (var database in new[] { _database, _timersDatabase })
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var candidate = database + suffix;
                if (File.Exists(candidate))
                {
                    File.Delete(candidate);
                }
            }
        }

        if (Directory.Exists(StillsDirectory))
        {
            Directory.Delete(StillsDirectory, recursive: true);
        }
    }
}

internal sealed class FakeFrameSource : ICameraFrameSource
{
    public Task<CameraFrame> CaptureAsync(CancellationToken cancellationToken)
        => Task.FromResult(new CameraFrame(TinyJpeg.Bytes, "image/jpeg"));
}

internal sealed class FixedFfmpegLocator(string? path) : IFfmpegLocator
{
    public string? Find() => path;
}

internal static class TinyJpeg
{
    public static readonly byte[] Bytes = Convert.FromBase64String(
        "/9j/4AAQSkZJRgABAgAAAQABAAD//gAQTGF2YzYwLjMxLjEwMgD/2wBDAAgEBAQEBAUFBQUFBQYGBgYGBgYGBgYGBgYHBwcICAgHBwcGBgcHCAgICAkJCQgICAgJCQoKCgwMCwsODg4RERT/xABMAAEBAAAAAAAAAAAAAAAAAAAABgEBAQAAAAAAAAAAAAAAAAAABgcQAQAAAAAAAAAAAAAAAAAAAAARAQAAAAAAAAAAAAAAAAAAAAD/wAARCAAQABADASIAAhEAAxEA/9oADAMBAAIRAxEAPwCLAFF/f//Z");
}
