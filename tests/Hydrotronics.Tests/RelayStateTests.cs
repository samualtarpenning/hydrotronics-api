using System.Net.Http.Json;
using Hydrotronics.Application.Devices;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Devices;
using Hydrotronics.Infrastructure.Persistence;
using Hydrotronics.Infrastructure.Seed;
using Hydrotronics.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hydrotronics.Tests;

public class RelayParseTests
{
    [Fact]
    public void RelayCommandResponseReadsStatusRelaysArray()
    {
        var relays = Esp8266Client.ParseRelays("""{"ok":true,"relays":[{"n":0,"on":true,"remainingSec":12},{"channel":1,"on":false,"mismatch":true}]}""");
        Assert.Equal(2, relays.Count);
        Assert.True(relays[0].On);
        Assert.Equal(12, relays[0].RemainingSec);
        Assert.Equal(1, relays[1].Index);
        Assert.True(relays[1].Mismatch);
    }
}

[Collection("api")]
public class RelayStateTests
{
    [Fact]
    public async Task HeartbeatWithoutRelaysStaysCompatible()
    {
        using var factory = new ApiFactory();
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Device-Key", "sim-relay-key");
        var response = await client.PostAsJsonAsync($"/api/devices/{DemoIds.RelayDevice}/heartbeat", new { firmware = "relay-1", rssi = -50 });
        response.EnsureSuccessStatusCode();
        var health = await response.Content.ReadFromJsonAsync<HealthBody>();
        Assert.True(health!.Online);
    }

    [Fact]
    public async Task HeartbeatRelayChangeBroadcastsActuatorStateChanged()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-06-15T18:00:00Z"));
        var gateway = new ScriptedGateway();
        var notifier = new FlakyNotifier();
        using var factory = new PollFactory(clock, gateway, notifier);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Device-Key", "sim-relay-key");

        var response = await client.PostAsJsonAsync($"/api/devices/{DemoIds.RelayDevice}/heartbeat", new
        {
            firmware = "relay-1",
            relays = new[]
            {
                new { channel = 0, on = true, remainingSec = 30, reason = "duration" }
            }
        });
        response.EnsureSuccessStatusCode();

        await using var scope = factory.Services.CreateAsyncScope();
        var light = await scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>().Actuators.SingleAsync(item => item.Id == DemoIds.Light);
        Assert.True(light.IsOn);
        Assert.Contains(notifier.DeliveredActuators, item => item.Id == DemoIds.Light && item.On);
    }

    [Fact]
    public async Task PollDriftBroadcastsActuatorStateChanged()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
        var localNight = new DateTime(2026, 6, 15, 3, 0, 0);
        var clock = new ManualTimeProvider(new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(localNight, DateTimeKind.Unspecified), zone), TimeSpan.Zero));
        var gateway = new ScriptedGateway();
        var notifier = new FlakyNotifier();
        using var factory = new PollFactory(clock, gateway, notifier);
        factory.CreateClient();

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
            var light = await db.Actuators.SingleAsync(item => item.Id == DemoIds.Light);
            light.IsOn = true;
            light.TurnedOnAt = clock.UtcNow.AddMinutes(-10);
            await db.SaveChangesAsync();
        }

        gateway.Scripts.Enqueue([new WireReading("temperature", 22, "C", null), new WireReading("humidity", 55, "%", null)]);
        gateway.RelayScripts.Enqueue(
        [
            new RelayWire(0, false),
            new RelayWire(1, false),
            new RelayWire(2, false),
            new RelayWire(3, false)
        ]);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<GrowService>().TickAsync(CancellationToken.None);
            var light = await scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>().Actuators.SingleAsync(item => item.Id == DemoIds.Light);
            Assert.False(light.IsOn);
        }

        Assert.Contains(notifier.DeliveredActuators, item => item.Id == DemoIds.Light && item.On == false);
    }

    [Fact]
    public async Task GpioMismatchRaisesAlert()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-06-15T18:00:00Z"));
        var gateway = new ScriptedGateway();
        var notifier = new FlakyNotifier();
        using var factory = new PollFactory(clock, gateway, notifier);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Device-Key", "sim-relay-key");

        var response = await client.PostAsJsonAsync($"/api/devices/{DemoIds.RelayDevice}/heartbeat", new
        {
            relays = new[]
            {
                new { channel = 1, on = true, mismatch = true, reason = "gpio" }
            }
        });
        response.EnsureSuccessStatusCode();

        Assert.Contains(notifier.DeliveredAlerts, alert => alert.Key == $"actuator:{DemoIds.Pump}:gpio-mismatch" && alert.Active);
        client.DefaultRequestHeaders.Remove("X-Device-Key");
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        var alerts = await client.GetFromJsonAsync<List<AlertBody>>("/api/alerts?activeOnly=true") ?? [];
        Assert.Contains(alerts, alert => alert.Key == $"actuator:{DemoIds.Pump}:gpio-mismatch");
    }

    private sealed class HealthBody
    {
        public bool Online { get; set; }
    }

    private sealed class AlertBody
    {
        public string Key { get; set; } = "";
    }
}
