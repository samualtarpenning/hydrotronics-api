using Hydrotronics.Application.Contracts;
using Hydrotronics.Application.Notifications;
using Hydrotronics.Application.Time;
using Hydrotronics.Infrastructure.Hosting;
using Hydrotronics.Infrastructure.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hydrotronics.Tests;

public class TimeSyncMonitorTests
{
    [Fact]
    public async Task ManualModeDoesNotNudgeOrBroadcast()
    {
        var time = new FakeTime
        {
            Current = Clock(ntp: false, synced: false, source: "manual", at: new DateTimeOffset(2024, 6, 15, 12, 0, 0, TimeSpan.Zero))
        };
        var live = new RecordingLive();
        var publisher = new RecordingPublisher();
        var monitor = Build(time, live, publisher);

        var delay = await monitor.CheckAsync(CancellationToken.None);

        Assert.Equal(0, time.EnsureCalls);
        Assert.Empty(live.Times);
        Assert.Equal(0, publisher.Calls);
        Assert.Equal(TimeSpan.FromSeconds(3600), delay);
    }

    [Fact]
    public async Task UnsyncedNtpTriggersEnsureSyncWithoutABroadcast()
    {
        var time = new FakeTime
        {
            Current = Clock(ntp: true, synced: false, source: "ntp", at: new DateTimeOffset(2026, 12, 18, 16, 0, 0, TimeSpan.Zero))
        };
        var live = new RecordingLive();
        var publisher = new RecordingPublisher();
        var monitor = Build(time, live, publisher);

        var delay = await monitor.CheckAsync(CancellationToken.None);

        Assert.Equal(1, time.EnsureCalls);
        Assert.Empty(live.Times);
        Assert.Equal(0, publisher.Calls);
        Assert.Equal(TimeSpan.FromSeconds(120), delay);
    }

    [Fact]
    public async Task BecomingSyncedBroadcastsTimeAndStatus()
    {
        var time = new FakeTime
        {
            SyncOnEnsure = true,
            Current = Clock(ntp: true, synced: false, source: "ntp", at: new DateTimeOffset(2026, 12, 18, 16, 0, 0, TimeSpan.Zero))
        };
        var live = new RecordingLive();
        var publisher = new RecordingPublisher();
        var monitor = Build(time, live, publisher);

        var delay = await monitor.CheckAsync(CancellationToken.None);

        Assert.Equal(1, time.EnsureCalls);
        var broadcast = Assert.Single(live.Times);
        Assert.True(broadcast.NtpSynced);
        Assert.Equal("ntp", broadcast.TimeSource);
        Assert.Equal(1, publisher.Calls);
        Assert.Equal(TimeSpan.FromSeconds(3600), delay);
    }

    [Fact]
    public async Task ALargeClockStepBroadcastsEvenWhenAlreadySynced()
    {
        var time = new FakeTime
        {
            Current = Clock(ntp: true, synced: true, source: "ntp", at: new DateTimeOffset(2026, 12, 18, 16, 0, 0, TimeSpan.Zero))
        };
        var live = new RecordingLive();
        var publisher = new RecordingPublisher();
        var monitor = Build(time, live, publisher, new TimeSyncOptions { ClockJumpSeconds = 30, IntervalSeconds = 3600, RetrySeconds = 120 });

        await monitor.CheckAsync(CancellationToken.None);
        Assert.Equal(0, time.EnsureCalls);
        Assert.Empty(live.Times);

        time.Current = Clock(ntp: true, synced: true, source: "ntp", at: new DateTimeOffset(2026, 12, 18, 16, 10, 0, TimeSpan.Zero));
        await monitor.CheckAsync(CancellationToken.None);

        Assert.Equal(0, time.EnsureCalls);
        Assert.Single(live.Times);
        Assert.Equal(1, publisher.Calls);
        Assert.Equal(new DateTimeOffset(2026, 12, 18, 16, 10, 0, TimeSpan.Zero), live.Times[0].ServerUtc);
    }

    private static TimeSyncMonitorService Build(FakeTime time, RecordingLive live, RecordingPublisher publisher, TimeSyncOptions? options = null)
    {
        options ??= new TimeSyncOptions();
        var services = new ServiceCollection();
        services.AddSingleton<ISystemTimeService>(time);
        services.AddSingleton<ILiveNotifier>(live);
        services.AddSingleton<ISystemStatusPublisher>(publisher);
        services.AddSingleton<IOptions<TimeSyncOptions>>(Options.Create(options));
        services.AddSingleton<ILogger<TimeSyncMonitorService>>(NullLogger<TimeSyncMonitorService>.Instance);
        services.AddSingleton<TimeSyncMonitorService>();
        return services.BuildServiceProvider().GetRequiredService<TimeSyncMonitorService>();
    }

    private static SystemTimeDto Clock(bool ntp, bool synced, string source, DateTimeOffset at) => new()
    {
        NtpEnabled = ntp,
        NtpSynced = synced,
        TimeSource = source,
        ServerUtc = at,
        TimeZoneId = "UTC"
    };

    private sealed class FakeTime : ISystemTimeService
    {
        public SystemTimeDto Current { get; set; } = new();
        public bool SyncOnEnsure { get; set; }
        public int EnsureCalls { get; private set; }

        public Task<SystemTimeReading> ReadAsync(CancellationToken cancellationToken)
            => Task.FromResult(new SystemTimeReading { Time = Current, ClockSyncKnown = true });

        public Task<SystemTimeDto> GetAsync(CancellationToken cancellationToken) => Task.FromResult(Current);

        public Task<SystemTimeDto> UpdateAsync(UpdateSystemTimeRequest request, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task EnsureSyncAsync(CancellationToken cancellationToken)
        {
            EnsureCalls++;
            if (SyncOnEnsure)
            {
                Current = new SystemTimeDto
                {
                    NtpEnabled = true,
                    NtpSynced = true,
                    TimeSource = "ntp",
                    TimeZoneId = Current.TimeZoneId,
                    ServerUtc = Current.ServerUtc
                };
            }

            return Task.CompletedTask;
        }
    }

    private sealed class RecordingLive : ILiveNotifier
    {
        public List<SystemTimeDto> Times { get; } = [];
        public Task TimeAsync(SystemTimeDto time, CancellationToken cancellationToken)
        {
            Times.Add(time);
            return Task.CompletedTask;
        }

        public Task ReadingsAsync(IReadOnlyList<ReadingDto> readings, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ActuatorAsync(ActuatorDto actuator, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task DeviceAsync(DeviceDto device, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task AlertAsync(AlertDto alert, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task TimersAsync(IReadOnlyList<TimerDto> timers, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SystemStatusAsync(SystemStatusDto status, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task LatchesAsync(IReadOnlyList<SafetyLatchDto> latches, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task RestartAsync(RestartEventDto restart, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task CameraStillAsync(CameraStillDto still, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class RecordingPublisher : ISystemStatusPublisher
    {
        public int Calls { get; private set; }
        public Task PublishAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return Task.CompletedTask;
        }
    }
}
