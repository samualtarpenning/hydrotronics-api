using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Security.Claims;
using Hydrotronics.Api.Realtime;
using Hydrotronics.Application.Contracts;
using Hydrotronics.Application.Exceptions;
using Hydrotronics.Application.Status;
using Hydrotronics.Application.Time;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Hosting;
using Hydrotronics.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hydrotronics.Tests;

public class SystemTimeServiceTests
{
    private static readonly DateTimeOffset HostNow = new(2026, 12, 18, 16, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ManualInstant = new(2024, 6, 15, 15, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task FallbackClockStoresAManualOffsetAndCanReturnToNtp()
    {
        await using var fixture = await Fixture.CreateAsync();
        var created = await fixture.Service.UpdateAsync(new UpdateSystemTimeRequest { UtcTime = ManualInstant }, CancellationToken.None);
        Assert.Equal("manual", created.TimeSource);
        Assert.False(created.NtpEnabled);
        Assert.False(created.NtpSynced);
        Assert.Equal(ManualInstant, created.ServerUtc);
        Assert.Equal("America/Chicago", created.TimeZoneId);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
        Assert.Equal((int)zone.GetUtcOffset(created.ServerUtc).TotalSeconds, created.UtcOffsetSeconds);
        Assert.Empty(fixture.Os.Calls);

        fixture.Db.ChangeTracker.Clear();
        var stored = await fixture.Db.Settings.SingleAsync();
        Assert.False(stored.NtpEnabled);
        Assert.NotEqual(0, stored.ManualUtcOffsetTicks);

        var zoneOnly = await fixture.Service.UpdateAsync(new UpdateSystemTimeRequest { UseNtp = false, TimeZoneId = "UTC" }, CancellationToken.None);
        Assert.Equal("UTC", zoneOnly.TimeZoneId);
        Assert.Equal(0, zoneOnly.UtcOffsetSeconds);
        Assert.Equal(ManualInstant, zoneOnly.ServerUtc);
        Assert.Equal("manual", zoneOnly.TimeSource);

        var restored = await fixture.Service.UpdateAsync(new UpdateSystemTimeRequest { UseNtp = true }, CancellationToken.None);
        Assert.True(restored.NtpEnabled);
        Assert.Equal("ntp", restored.TimeSource);
        Assert.Equal(HostNow, restored.ServerUtc);
        fixture.Db.ChangeTracker.Clear();
        stored = await fixture.Db.Settings.SingleAsync();
        Assert.True(stored.NtpEnabled);
        Assert.Equal(0, stored.ManualUtcOffsetTicks);
    }

    [Fact]
    public async Task ValidationRejectsEmptyUnknownZoneMissingManualTimeAndOutOfRangeInstants()
    {
        await using var fixture = await Fixture.CreateAsync();
        await Assert.ThrowsAsync<AppValidationException>(() => fixture.Service.UpdateAsync(new UpdateSystemTimeRequest(), CancellationToken.None));
        await Assert.ThrowsAsync<AppValidationException>(() => fixture.Service.UpdateAsync(new UpdateSystemTimeRequest { TimeZoneId = "Mars/Olympus" }, CancellationToken.None));
        await Assert.ThrowsAsync<AppValidationException>(() => fixture.Service.UpdateAsync(new UpdateSystemTimeRequest { TimeZoneId = "   " }, CancellationToken.None));
        await Assert.ThrowsAsync<AppValidationException>(() => fixture.Service.UpdateAsync(new UpdateSystemTimeRequest { UseNtp = false }, CancellationToken.None));
        await Assert.ThrowsAsync<AppValidationException>(() => fixture.Service.UpdateAsync(new UpdateSystemTimeRequest { UtcTime = new DateTimeOffset(2019, 12, 31, 23, 59, 59, TimeSpan.Zero) }, CancellationToken.None));
        await Assert.ThrowsAsync<AppValidationException>(() => fixture.Service.UpdateAsync(new UpdateSystemTimeRequest { UtcTime = new DateTimeOffset(2100, 1, 1, 0, 0, 1, TimeSpan.Zero) }, CancellationToken.None));
        await Assert.ThrowsAsync<AppValidationException>(() => fixture.Service.UpdateAsync(new UpdateSystemTimeRequest { UseNtp = true, UtcTime = new DateTimeOffset(1999, 1, 1, 0, 0, 0, TimeSpan.Zero) }, CancellationToken.None));

        var earliest = await fixture.Service.UpdateAsync(new UpdateSystemTimeRequest { UtcTime = SystemTimeService.EarliestUtc }, CancellationToken.None);
        Assert.Equal(SystemTimeService.EarliestUtc, earliest.ServerUtc);
        var latest = await fixture.Service.UpdateAsync(new UpdateSystemTimeRequest { UseNtp = false, UtcTime = SystemTimeService.LatestUtc }, CancellationToken.None);
        Assert.Equal(SystemTimeService.LatestUtc, latest.ServerUtc);

        fixture.Db.ChangeTracker.Clear();
        var stored = await fixture.Db.Settings.SingleAsync();
        Assert.Equal("America/Chicago", stored.TimeZoneId);
        Assert.False(stored.NtpEnabled);
    }

    [Fact]
    public async Task HostHelperSetsTheOsClockAndClearsTheStoredOffset()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Os.Status = new OsClockStatus(true, true, HostNow);
        var updated = await fixture.Service.UpdateAsync(new UpdateSystemTimeRequest { UtcTime = ManualInstant }, CancellationToken.None);
        Assert.Contains(fixture.Os.Calls, call => call.StartsWith("set-utc:", StringComparison.Ordinal));
        Assert.False(updated.NtpEnabled);
        Assert.False(updated.NtpSynced);
        Assert.Equal("manual", updated.TimeSource);
        Assert.Equal(ManualInstant, updated.ServerUtc);
        fixture.Db.ChangeTracker.Clear();
        Assert.Equal(0, (await fixture.Db.Settings.SingleAsync()).ManualUtcOffsetTicks);

        fixture.Os.Calls.Clear();
        fixture.Os.Status = new OsClockStatus(false, false, ManualInstant);
        var enabled = await fixture.Service.UpdateAsync(new UpdateSystemTimeRequest { UseNtp = true, UtcTime = ManualInstant, TimeZoneId = "UTC" }, CancellationToken.None);
        Assert.Contains("set-ntp", fixture.Os.Calls);
        Assert.DoesNotContain(fixture.Os.Calls, call => call.StartsWith("set-utc:", StringComparison.Ordinal));
        Assert.True(enabled.NtpEnabled);
        Assert.True(enabled.NtpSynced);
        Assert.Equal("ntp", enabled.TimeSource);
        Assert.Equal("UTC", enabled.TimeZoneId);
        Assert.Equal(0, enabled.UtcOffsetSeconds);
        Assert.Equal(ManualInstant, enabled.ServerUtc);

        fixture.Os.Calls.Clear();
        fixture.Os.FailSets = true;
        await Assert.ThrowsAsync<ConflictException>(() => fixture.Service.UpdateAsync(new UpdateSystemTimeRequest { UtcTime = HostNow }, CancellationToken.None));
        fixture.Db.ChangeTracker.Clear();
        Assert.True((await fixture.Db.Settings.SingleAsync()).NtpEnabled);
    }

    [Fact]
    public async Task EnsureSyncRunsOnlyWhenNtpIsOnAndUnsynchronized()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Os.Status = new OsClockStatus(true, false, HostNow);
        await fixture.Service.EnsureSyncAsync(CancellationToken.None);
        Assert.Equal(["ensure-sync"], fixture.Os.Calls);

        fixture.Os.Calls.Clear();
        fixture.Os.Status = new OsClockStatus(true, true, HostNow);
        await fixture.Service.EnsureSyncAsync(CancellationToken.None);
        fixture.Os.Status = new OsClockStatus(false, false, HostNow);
        await fixture.Service.EnsureSyncAsync(CancellationToken.None);
        fixture.Os.Status = null;
        await fixture.Service.EnsureSyncAsync(CancellationToken.None);
        Assert.Empty(fixture.Os.Calls);
    }

    [Fact]
    public async Task ClockSyncIsKnownFromTheHelperOrFromManualMode()
    {
        await using var fixture = await Fixture.CreateAsync();
        var fallback = await fixture.Service.ReadAsync(CancellationToken.None);
        Assert.False(fallback.ClockSyncKnown);
        Assert.True(fallback.Time.NtpEnabled);
        Assert.False(fallback.Time.NtpSynced);

        await fixture.Service.UpdateAsync(new UpdateSystemTimeRequest { UtcTime = ManualInstant }, CancellationToken.None);
        var manual = await fixture.Service.ReadAsync(CancellationToken.None);
        Assert.True(manual.ClockSyncKnown);
        Assert.False(manual.Time.NtpSynced);

        fixture.Os.Status = new OsClockStatus(true, true, HostNow);
        var live = await fixture.Service.ReadAsync(CancellationToken.None);
        Assert.True(live.ClockSyncKnown);
        Assert.True(live.Time.NtpSynced);
        Assert.Equal("ntp", live.Time.TimeSource);
    }

    [Fact]
    public async Task MissingHelperDoesNotCallSudo()
    {
        var clock = new HydrotronicsOsClock(TestClock.AbsentHelperPath, NullLogger.Instance);
        Assert.Null(await clock.TryStatusAsync(CancellationToken.None));
        Assert.False(await clock.TryEnsureSyncAsync(CancellationToken.None));
    }

    [Fact]
    public void StatusParserReadsTheHelperContract()
    {
        var parsed = HydrotronicsOsClock.Parse("""
            NTP=yes
            NTPSynchronized=no
            UTC=2026-06-15 18:00:00
            """);
        Assert.NotNull(parsed);
        Assert.True(parsed!.NtpEnabled);
        Assert.False(parsed.NtpSynchronized);
        Assert.Equal(new DateTimeOffset(2026, 6, 15, 18, 0, 0, TimeSpan.Zero), parsed.Utc);
        Assert.Null(HydrotronicsOsClock.Parse("NTP=maybe\n"));
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string _path;
        public HydrotronicsDbContext Db { get; }
        public SystemTimeService Service { get; }
        public FakeOs Os { get; }

        private Fixture(string path, HydrotronicsDbContext db, SystemTimeService service, FakeOs os)
        {
            _path = path;
            Db = db;
            Service = service;
            Os = os;
        }

        public static async Task<Fixture> CreateAsync()
        {
            var path = Path.Combine(Path.GetTempPath(), $"hydro-time-{Guid.NewGuid():N}.db");
            var options = new DbContextOptionsBuilder<HydrotronicsDbContext>().UseSqlite($"Data Source={path}").Options;
            var db = new HydrotronicsDbContext(options);
            await db.Database.EnsureCreatedAsync();
            db.Settings.Add(new GrowSettings { TimeZoneId = "America/Chicago", NtpEnabled = true });
            await db.SaveChangesAsync();
            var os = new FakeOs();
            var service = new SystemTimeService(db, new ManualTimeProvider(HostNow), os, NullLogger<SystemTimeService>.Instance);
            return new Fixture(path, db, service, os);
        }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var candidate = _path + suffix;
                if (File.Exists(candidate))
                {
                    File.Delete(candidate);
                }
            }
        }
    }

    private sealed class FakeOs : IOsClock
    {
        public OsClockStatus? Status { get; set; }
        public List<string> Calls { get; } = [];
        public bool FailSets { get; set; }

        public Task<OsClockStatus?> TryStatusAsync(CancellationToken cancellationToken) => Task.FromResult(Status);

        public Task<bool> TryEnableNtpAsync(CancellationToken cancellationToken)
        {
            Calls.Add("set-ntp");
            if (FailSets || Status is null)
            {
                return Task.FromResult(false);
            }

            Status = Status with { NtpEnabled = true, NtpSynchronized = true };
            return Task.FromResult(true);
        }

        public Task<bool> TrySetUtcAsync(DateTimeOffset utc, CancellationToken cancellationToken)
        {
            var universal = utc.ToUniversalTime();
            Calls.Add("set-utc:" + universal.ToString("O"));
            if (FailSets || Status is null)
            {
                return Task.FromResult(false);
            }

            Status = new OsClockStatus(false, false, universal);
            return Task.FromResult(true);
        }

        public Task<bool> TryEnsureSyncAsync(CancellationToken cancellationToken)
        {
            Calls.Add("ensure-sync");
            if (Status is null)
            {
                return Task.FromResult(false);
            }

            Status = Status with { NtpSynchronized = true };
            return Task.FromResult(true);
        }
    }
}

[Collection("api")]
public class SystemTimeApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;
    private readonly HttpClient _client;

    public SystemTimeApiTests(ApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
        _client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
    }

    [Fact]
    public async Task GetTimeDashboardAndStatusExposeTheServerClock()
    {
        await ResetAsync();
        var time = await _client.GetFromJsonAsync<SystemTimeDto>("/api/system/time");
        Assert.NotNull(time);
        Assert.Equal("America/Chicago", time!.TimeZoneId);
        Assert.Equal("ntp", time.TimeSource);
        Assert.True(time.NtpEnabled);
        Assert.False(time.NtpSynced);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(time.TimeZoneId);
        Assert.Equal((int)zone.GetUtcOffset(time.ServerUtc).TotalSeconds, time.UtcOffsetSeconds);
        Assert.True((time.ServerUtc - DateTimeOffset.UtcNow).Duration() < TimeSpan.FromMinutes(2));

        var dashboard = await _client.GetFromJsonAsync<DashboardDto>("/api/dashboard");
        Assert.NotNull(dashboard?.Time);
        Assert.Equal("America/Chicago", dashboard!.Time.TimeZoneId);
        Assert.Equal("vegetative", dashboard.ActiveStage);
        Assert.Equal(ServerVersion.Current, dashboard.ServerVersion);
        Assert.DoesNotContain("+", dashboard.ServerVersion);

        var pushed = await _client.PostAsJsonAsync("/api/system/host-metrics", new { collectedUtc = DateTimeOffset.UtcNow, clockSynced = true });
        Assert.Equal(HttpStatusCode.NoContent, pushed.StatusCode);
        var status = await _client.GetFromJsonAsync<SystemStatusDto>("/api/system/status");
        Assert.NotNull(status?.Time);
        Assert.Equal("ntp", status!.Time.TimeSource);
        Assert.True(status.ClockSynced);
        Assert.Equal(dashboard.ServerVersion, status.ServerVersion);
    }

    [Fact]
    public async Task PutChangesZoneThenManualUtcThenNtp()
    {
        await ResetAsync();
        var zone = await _client.PutAsJsonAsync("/api/system/time", new { timeZoneId = "UTC" });
        zone.EnsureSuccessStatusCode();
        var zoned = await zone.Content.ReadFromJsonAsync<SystemTimeDto>();
        Assert.NotNull(zoned);
        Assert.Equal("UTC", zoned!.TimeZoneId);
        Assert.Equal(0, zoned.UtcOffsetSeconds);
        Assert.Equal("ntp", zoned.TimeSource);
        Assert.True(zoned.NtpEnabled);

        var requested = new DateTimeOffset(2024, 6, 15, 15, 30, 0, TimeSpan.Zero);
        var manual = await _client.PutAsJsonAsync("/api/system/time", new { utcTime = requested });
        manual.EnsureSuccessStatusCode();
        var shifted = await manual.Content.ReadFromJsonAsync<SystemTimeDto>();
        Assert.NotNull(shifted);
        Assert.Equal("manual", shifted!.TimeSource);
        Assert.False(shifted.NtpEnabled);
        Assert.False(shifted.NtpSynced);
        Assert.InRange((shifted.ServerUtc - requested).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(5));

        var status = await _client.GetFromJsonAsync<SystemStatusDto>("/api/system/status");
        Assert.NotNull(status);
        Assert.False(status!.ClockSynced);
        Assert.Equal("manual", status.Time.TimeSource);

        var ntp = await _client.PutAsJsonAsync("/api/system/time", new { useNtp = true, timeZoneId = "America/Chicago" });
        ntp.EnsureSuccessStatusCode();
        var restored = await ntp.Content.ReadFromJsonAsync<SystemTimeDto>();
        Assert.NotNull(restored);
        Assert.Equal("ntp", restored!.TimeSource);
        Assert.True(restored.NtpEnabled);
        Assert.Equal("America/Chicago", restored.TimeZoneId);
        Assert.True((restored.ServerUtc - DateTimeOffset.UtcNow).Duration() < TimeSpan.FromMinutes(2));
    }

    [Fact]
    public async Task PutRejectsInvalidPayloads()
    {
        await ResetAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PutAsync("/api/system/time", new StringContent("{}", Encoding.UTF8, "application/json"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PutAsJsonAsync("/api/system/time", new { timeZoneId = "Mars/Olympus" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PutAsJsonAsync("/api/system/time", new { useNtp = false })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PutAsJsonAsync("/api/system/time", new { utcTime = new DateTimeOffset(2019, 12, 31, 23, 59, 59, TimeSpan.Zero) })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PutAsJsonAsync("/api/system/time", new { utcTime = new DateTimeOffset(2100, 1, 1, 0, 0, 1, TimeSpan.Zero) })).StatusCode);

        var unchanged = await _client.GetFromJsonAsync<SystemTimeDto>("/api/system/time");
        Assert.Equal("America/Chicago", unchanged!.TimeZoneId);
        Assert.Equal("ntp", unchanged.TimeSource);
    }

    [Fact]
    public async Task SignalRSendsTimeOnConnectAndOnPut()
    {
        await ResetAsync();
        var times = new List<SystemTimeDto>();
        var statuses = new List<SystemStatusDto>();
        var gate = new object();
        await using var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(_factory.Server.BaseAddress, "/hubs/live?access_token=test-key"), options =>
            {
                options.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
            })
            .Build();
        connection.On<SystemTimeDto>("TimeUpdated", dto =>
        {
            lock (gate)
            {
                times.Add(dto);
            }
        });
        connection.On<SystemStatusDto>("SystemStatusUpdated", dto =>
        {
            lock (gate)
            {
                statuses.Add(dto);
            }
        });

        await connection.StartAsync();
        await WaitUntil(() =>
        {
            lock (gate)
            {
                return times.Count >= 1 && statuses.Any(item => item.ServerVersion == ServerVersion.Current);
            }
        });
        lock (gate)
        {
            Assert.Equal("America/Chicago", times[0].TimeZoneId);
            Assert.False(string.IsNullOrWhiteSpace(times[0].TimeSource));
            Assert.Contains(statuses, item => item.ServerVersion == ServerVersion.Current && item.Time.TimeZoneId == "America/Chicago");
        }

        var put = await _client.PutAsJsonAsync("/api/system/time", new { timeZoneId = "UTC" });
        put.EnsureSuccessStatusCode();
        await WaitUntil(() =>
        {
            lock (gate)
            {
                return times.Any(item => item.TimeZoneId == "UTC") && statuses.Any(item => item.Time.TimeZoneId == "UTC");
            }
        });
        await connection.StopAsync();
        await ResetAsync();
    }

    [Fact]
    public async Task OnConnectedAsyncSendsSystemStatusWithServerVersionToTheCaller()
    {
        var clients = new SplitCallerClients();
        var hub = new LiveHub(new StubTime(), new StubStatus(new SystemStatusDto { ServerVersion = "v4.1.2" }), NullLogger<LiveHub>.Instance);
        hub.Clients = clients;
        hub.Context = new ConnectedContext();

        await hub.OnConnectedAsync();

        var sent = Assert.Single(clients.CallerProxy.Sent, item => item.Name == "SystemStatusUpdated");
        var dto = Assert.IsType<SystemStatusDto>(sent.Args[0]);
        Assert.Equal("v4.1.2", dto.ServerVersion);
        Assert.Contains(clients.CallerProxy.Sent, item => item.Name == "TimeUpdated");
        Assert.Empty(clients.AllProxy.Sent);
    }

    [Fact]
    public async Task ConnectingClientSurvivesAFailedTimeSend()
    {
        var hub = new LiveHub(new StubTime(), new StubStatus(), NullLogger<LiveHub>.Instance);
        var proxy = new ScriptedProxy();
        proxy.FailNext(new IOException("transient"));
        hub.Clients = new CallerClients(proxy);
        hub.Context = new ConnectedContext();
        await hub.OnConnectedAsync();
        Assert.Contains(proxy.Sent, item => item.Name == "SystemStatusUpdated");

        var broken = new LiveHub(new StubTime { Error = new IOException("database") }, new StubStatus(), NullLogger<LiveHub>.Instance);
        var brokenProxy = new ScriptedProxy();
        broken.Clients = new CallerClients(brokenProxy);
        broken.Context = new ConnectedContext();
        await broken.OnConnectedAsync();
        var status = Assert.Single(brokenProxy.Sent, item => item.Name == "SystemStatusUpdated");
        Assert.Equal("v4.1.2", Assert.IsType<SystemStatusDto>(status.Args[0]).ServerVersion);
    }

    [Fact]
    public async Task StatusFailureOnConnectStillSendsTime()
    {
        var proxy = new ScriptedProxy();
        var hub = new LiveHub(new StubTime(), new StubStatus { Error = new IOException("status") }, NullLogger<LiveHub>.Instance);
        hub.Clients = new CallerClients(proxy);
        hub.Context = new ConnectedContext();

        await hub.OnConnectedAsync();

        Assert.Contains(proxy.Sent, item => item.Name == "TimeUpdated");
        Assert.DoesNotContain(proxy.Sent, item => item.Name == "SystemStatusUpdated");

        var sendProxy = new ScriptedProxy();
        sendProxy.FailOn("SystemStatusUpdated", new IOException("status send"));
        var sendFails = new LiveHub(new StubTime(), new StubStatus(), NullLogger<LiveHub>.Instance);
        sendFails.Clients = new CallerClients(sendProxy);
        sendFails.Context = new ConnectedContext();
        await sendFails.OnConnectedAsync();
        Assert.Contains(sendProxy.Sent, item => item.Name == "TimeUpdated");
        Assert.DoesNotContain(sendProxy.Sent, item => item.Name == "SystemStatusUpdated");
    }

    private async Task ResetAsync()
    {
        var response = await _client.PutAsJsonAsync("/api/system/time", new { useNtp = true, timeZoneId = "America/Chicago" });
        response.EnsureSuccessStatusCode();
    }

    private static async Task WaitUntil(Func<bool> ready)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!ready())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Timed out waiting for SignalR time.");
            }

            await Task.Delay(50);
        }
    }

    private sealed class StubStatus : ISystemStatusSource
    {
        public StubStatus()
        {
        }

        public StubStatus(SystemStatusDto status) => Status = status;

        public Exception? Error { get; init; }
        public SystemStatusDto Status { get; init; } = new() { ServerVersion = "v4.1.2" };

        public Task<SystemStatusDto> BuildAsync(CancellationToken cancellationToken)
            => Error is null ? Task.FromResult(Status) : Task.FromException<SystemStatusDto>(Error);
    }

    private sealed class StubTime : ISystemTimeService
    {
        public Exception? Error { get; init; }
        private readonly SystemTimeDto _time = new()
        {
            ServerUtc = DateTimeOffset.UnixEpoch,
            TimeZoneId = "UTC",
            TimeSource = "ntp",
            NtpEnabled = true
        };

        public Task<SystemTimeReading> ReadAsync(CancellationToken cancellationToken) => throw Error ?? new NotSupportedException();
        public Task<SystemTimeDto> GetAsync(CancellationToken cancellationToken)
            => Error is null ? Task.FromResult(_time) : Task.FromException<SystemTimeDto>(Error);
        public Task<SystemTimeDto> UpdateAsync(UpdateSystemTimeRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task EnsureSyncAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class SplitCallerClients : IHubCallerClients
    {
        public ScriptedProxy CallerProxy { get; } = new();
        public ScriptedProxy AllProxy { get; } = new();
        public IClientProxy Caller => CallerProxy;
        public IClientProxy All => AllProxy;
        public IClientProxy Others => Caller;
        public IClientProxy OthersInGroup(string groupName) => Caller;
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => Caller;
        public IClientProxy Client(string connectionId) => Caller;
        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => Caller;
        public IClientProxy Group(string groupName) => Caller;
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => Caller;
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => Caller;
        public IClientProxy User(string userId) => Caller;
        public IClientProxy Users(IReadOnlyList<string> userIds) => Caller;
    }

    private sealed class CallerClients(IClientProxy caller) : IHubCallerClients
    {
        public IClientProxy Caller { get; } = caller;
        public IClientProxy Others => Caller;
        public IClientProxy OthersInGroup(string groupName) => Caller;
        public IClientProxy All => Caller;
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => Caller;
        public IClientProxy Client(string connectionId) => Caller;
        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => Caller;
        public IClientProxy Group(string groupName) => Caller;
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => Caller;
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => Caller;
        public IClientProxy User(string userId) => Caller;
        public IClientProxy Users(IReadOnlyList<string> userIds) => Caller;
    }

    private sealed class ConnectedContext : HubCallerContext
    {
        public override string ConnectionId => "time-test";
        public override string? UserIdentifier => null;
        public override ClaimsPrincipal? User => null;
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override IFeatureCollection Features { get; } = new FeatureCollection();
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort()
        {
        }
    }
}
