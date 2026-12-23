using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hydrotronics.Application.Contracts;
using Hydrotronics.Infrastructure.Seed;
using Hydrotronics.Infrastructure.Services;
using Hydrotronics.TimersService.Contracts;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hydrotronics.Tests;

public class TimersV2EndToEndTests
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    [Fact]
    public async Task DayAliasesAndActuatorResolutionRoundTrip()
    {
        await using var host = await TestHost.StartAsync();
        var created = await host.Client.PostAsJsonAsync("/api/v2/timers/rules", new
        {
            actuatorId = "act-lights",
            deviceKind = "light",
            name = "Alias lights",
            mode = "Window",
            daysOfWeek = new object[] { "mon", "Tue", 3 },
            startTime = "01:00:00",
            endTime = "01:30:00",
            desiredOn = true
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var dto = await created.Content.ReadFromJsonAsync<TimerRuleDto>(Json);
        Assert.Equal(DemoIds.Light, dto!.ActuatorId);
        Assert.Equal("lights", dto.DeviceKind);
        Assert.Equal(["Monday", "Tuesday", "Wednesday"], dto.DaysOfWeek);

        var omitted = await host.Client.PostAsJsonAsync("/api/v2/timers/rules", new
        {
            deviceKind = "fan",
            name = "Omitted actuator",
            mode = "Window",
            daysOfWeek = new[] { "Thursday" },
            startTime = "03:00:00",
            endTime = "03:15:00",
            desiredOn = true
        });
        Assert.Equal(HttpStatusCode.Created, omitted.StatusCode);
        var fan = await omitted.Content.ReadFromJsonAsync<TimerRuleDto>(Json);
        Assert.Equal(DemoIds.Fan, fan!.ActuatorId);
    }

    [Fact]
    public async Task BatchIsAtomicAndHonorsReplaceAndDryRun()
    {
        await using var host = await TestHost.StartAsync();
        var first = await host.CreateAsync(new
        {
            deviceKind = "exhaust",
            name = "Keep exhaust",
            mode = "Window",
            daysOfWeek = new[] { "Sunday" },
            startTime = "04:00:00",
            endTime = "04:10:00",
            desiredOn = true
        });

        var invalid = await host.Client.PostAsJsonAsync("/api/v2/timers/rules/batch", new
        {
            rules = new object[]
            {
                new { deviceKind = "exhaust", name = "Good", mode = "Window", daysOfWeek = new[] { "Monday" }, startTime = "05:00:00", endTime = "05:10:00", desiredOn = true },
                new { deviceKind = "exhaust", name = "Bad", mode = "Interval", onSeconds = 0, offSeconds = 2 }
            }
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var problem = await invalid.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(problem.GetProperty("errors").TryGetProperty("rules[1].onSeconds", out _));
        var listed = await host.Client.GetFromJsonAsync<List<TimerRuleDto>>("/api/v2/timers/rules?deviceKind=exhaust", Json);
        Assert.DoesNotContain(listed!, rule => rule.Name == "Good");
        Assert.Contains(listed!, rule => rule.Id == first.Id);

        var dry = await host.Client.PostAsJsonAsync("/api/v2/timers/rules/batch", new
        {
            dryRun = true,
            replaceExisting = "none",
            rules = new[]
            {
                new { deviceKind = "exhaust", name = "Dry", mode = "Window", daysOfWeek = new[] { "Tuesday" }, startTime = "05:00:00", endTime = "05:10:00", desiredOn = true }
            }
        });
        Assert.Equal(HttpStatusCode.OK, dry.StatusCode);
        var dryBody = await dry.Content.ReadFromJsonAsync<TimerRuleBatchResultDto>(Json);
        Assert.True(dryBody!.DryRun);
        Assert.Single(dryBody.Created);
        listed = await host.Client.GetFromJsonAsync<List<TimerRuleDto>>("/api/v2/timers/rules?deviceKind=exhaust", Json);
        Assert.DoesNotContain(listed!, rule => rule.Name == "Dry");

        var replaced = await host.Client.PostAsJsonAsync("/api/v2/timers/rules/batch", new
        {
            replaceExisting = "devices",
            rules = new[]
            {
                new { deviceKind = "exhaust", name = "Replacement", mode = "Window", daysOfWeek = new[] { "Wednesday" }, startTime = "05:00:00", endTime = "05:10:00", desiredOn = true }
            }
        });
        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        var replaceBody = await replaced.Content.ReadFromJsonAsync<TimerRuleBatchResultDto>(Json);
        Assert.Contains(first.Id, replaceBody!.Deleted);
        listed = await host.Client.GetFromJsonAsync<List<TimerRuleDto>>("/api/v2/timers/rules?deviceKind=exhaust", Json);
        Assert.DoesNotContain(listed!, rule => rule.Id == first.Id);
        Assert.Contains(listed!, rule => rule.Name == "Replacement");
    }

    [Fact]
    public async Task OverlapConflictIncludesConflictingRuleIds()
    {
        await using var host = await TestHost.StartAsync();
        var existing = await host.CreateAsync(new
        {
            deviceKind = "pump",
            name = "Pump base",
            mode = "Window",
            daysOfWeek = new[] { "Friday" },
            startTime = "10:00:00",
            endTime = "11:00:00",
            desiredOn = true
        });
        var overlap = await host.Client.PostAsJsonAsync("/api/v2/timers/rules", new
        {
            deviceKind = "pump",
            name = "Pump overlap",
            mode = "Window",
            daysOfWeek = new[] { "Friday" },
            startTime = "10:30:00",
            endTime = "11:30:00",
            desiredOn = false
        });
        Assert.Equal(HttpStatusCode.Conflict, overlap.StatusCode);
        var body = await overlap.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(existing.Id, body.GetProperty("conflictingRuleIds").EnumerateArray().Select(item => item.GetGuid()));
    }

    [Fact]
    public async Task PreviewSegmentsCoverTheDayAndLayerOverrides()
    {
        await using var host = await TestHost.StartAsync();
        await host.CreateAsync(new
        {
            deviceKind = "fan",
            name = "Fan morning",
            mode = "Window",
            startTime = "06:00:00",
            endTime = "07:00:00",
            desiredOn = true
        });

        var chicago = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, chicago).DateTime);
        var before = await host.Client.GetFromJsonAsync<TimerPreviewDto>($"/api/v2/timers/preview?date={today:yyyy-MM-dd}&deviceKind=fan", Json);
        var fan = Assert.Single(before!.Devices);
        Assert.NotEmpty(fan.Intervals);
        Assert.Equal(0, fan.Segments[0].StartSecond);
        Assert.Equal(86400, fan.Segments[^1].EndSecond);
        Assert.Equal(86400, fan.Segments.Sum(segment => segment.EndSecond - segment.StartSecond));

        var overrideResponse = await host.Client.PostAsJsonAsync($"/api/actuators/{DemoIds.Fan}/override", new { on = false, durationSeconds = 600, reason = "preview" });
        Assert.True(overrideResponse.IsSuccessStatusCode, await overrideResponse.Content.ReadAsStringAsync());
        var after = await host.Client.GetFromJsonAsync<TimerPreviewDto>($"/api/v2/timers/preview?date={today:yyyy-MM-dd}&deviceKind=fan", Json);
        Assert.Contains(after!.Devices.Single().Segments, segment => segment.Source == "override" && !segment.On);
        await host.Client.DeleteAsync($"/api/actuators/{DemoIds.Fan}/override");
    }

    [Fact]
    public async Task ControlLoopHonorsV2PrecedenceAndPulses()
    {
        await using var host = await TestHost.StartAsync();
        await host.CreateAsync(new
        {
            deviceKind = "exhaust",
            name = "Force exhaust on",
            mode = "Interval",
            onSeconds = 86400,
            offSeconds = 1
        });

        await host.TickAsync();
        var actuators = await host.Client.GetFromJsonAsync<List<ActuatorDto>>("/api/actuators", Json);
        var exhaust = actuators!.Single(item => item.Id == DemoIds.Exhaust);
        Assert.True(exhaust.On);
        Assert.Equal("timerRule", exhaust.Source);

        var forced = await host.Client.PostAsJsonAsync($"/api/actuators/{DemoIds.Exhaust}/override", new { on = false, durationSeconds = 600, reason = "hold" });
        Assert.True(forced.IsSuccessStatusCode, await forced.Content.ReadAsStringAsync());
        await host.TickAsync();
        actuators = await host.Client.GetFromJsonAsync<List<ActuatorDto>>("/api/actuators", Json);
        exhaust = actuators!.Single(item => item.Id == DemoIds.Exhaust);
        Assert.False(exhaust.On);
        await host.Client.DeleteAsync($"/api/actuators/{DemoIds.Exhaust}/override");

        await host.CreateAsync(new
        {
            deviceKind = "pump",
            name = "Pump pulse",
            mode = "Interval",
            onSeconds = 1,
            offSeconds = 1
        });
        await host.TickAsync();
        actuators = await host.Client.GetFromJsonAsync<List<ActuatorDto>>("/api/actuators", Json);
        var pump = actuators!.Single(item => item.Id == DemoIds.Pump);
        var first = pump.On;
        var flipped = false;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(250);
            await host.TickAsync();
            actuators = await host.Client.GetFromJsonAsync<List<ActuatorDto>>("/api/actuators", Json);
            pump = actuators!.Single(item => item.Id == DemoIds.Pump);
            if (pump.On != first)
            {
                flipped = true;
                break;
            }
        }

        Assert.True(flipped);
        Assert.Equal("timerRule", pump.Source);
    }

    [Fact]
    public async Task RuleWritesBroadcastTimersUpdated()
    {
        await using var host = await TestHost.StartAsync();
        var received = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(host.Factory.Server.BaseAddress!, "/hubs/live"), options =>
            {
                options.HttpMessageHandlerFactory = _ => host.Factory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                options.Headers["X-Api-Key"] = "test-key";
            })
            .Build();
        connection.On<JsonElement, JsonElement>("TimersUpdated", (_, meta) => received.TrySetResult(meta));
        await connection.StartAsync();

        var created = await host.CreateAsync(new
        {
            deviceKind = "lights",
            name = "Broadcast lights",
            mode = "Window",
            daysOfWeek = new[] { "Saturday" },
            startTime = "12:00:00",
            endTime = "12:05:00",
            desiredOn = false
        });

        var completed = await Task.WhenAny(received.Task, Task.Delay(5000));
        Assert.Same(received.Task, completed);
        var meta = await received.Task;
        Assert.True(meta.GetProperty("rulesVersion").GetInt64() >= 1);
        Assert.Contains(created.Id, meta.GetProperty("changedRuleIds").EnumerateArray().Select(item => item.GetGuid()));
        await connection.StopAsync();
    }

    [Fact]
    public async Task ClientErrorsAreNotLoggedAsUnhandled()
    {
        await using var host = await TestHost.StartAsync();
        var logs = new ListLoggerProvider();
        await using var factory = host.Factory.WithWebHostBuilder(builder => builder.ConfigureServices(services => services.AddSingleton<ILoggerProvider>(logs)));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        var bad = await client.PostAsJsonAsync("/api/v2/timers/rules", new { deviceKind = "fan", name = "Bad", mode = "Interval", onSeconds = 0, offSeconds = 2 });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.DoesNotContain(logs.Messages, message => message.Contains("Unhandled request error", StringComparison.OrdinalIgnoreCase)
            || message.Contains("unhandled exception", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task SwaggerDescribesBatchAndPreview()
    {
        await using var host = await TestHost.StartAsync();
        using var bare = host.Factory.CreateClient();
        var json = await bare.GetStringAsync("/swagger/v1/swagger.json");
        Assert.Contains("/api/v2/timers/rules/batch", json, StringComparison.Ordinal);
        Assert.Contains("full-day segments", json, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class TestHost : IAsyncDisposable
    {
        public required ApiFactory Factory { get; init; }
        public required HttpClient Client { get; init; }

        public static Task<TestHost> StartAsync()
        {
            var factory = new ApiFactory();
            var client = factory.CreateClient();
            client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
            return Task.FromResult(new TestHost { Factory = factory, Client = client });
        }

        public async Task<TimerRuleDto> CreateAsync(object body)
        {
            var response = await Client.PostAsJsonAsync("/api/v2/timers/rules", body);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<TimerRuleDto>(Json))!;
        }

        public async Task TickAsync()
        {
            await using var scope = Factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<GrowService>().TickAsync(CancellationToken.None);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Factory.DisposeAsync();
        }
    }

    private sealed class ListLoggerProvider : ILoggerProvider
    {
        public List<string> Messages { get; } = [];
        public ILogger CreateLogger(string categoryName) => new ListLogger(Messages);
        public void Dispose()
        {
        }

        private sealed class ListLogger(List<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => messages.Add(formatter(state, exception) + " " + exception);
        }
    }
}
