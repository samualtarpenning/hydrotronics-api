using Hydrotronics.Application.Contracts;
using Hydrotronics.Application.Notifications;
using Hydrotronics.Application.Time;
using Hydrotronics.Infrastructure.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hydrotronics.Infrastructure.Hosting;

/// <summary>
/// On startup, and then hourly, makes sure an NTP-managed clock is actually synchronized.
/// While NTP is on but not synced, it retries every couple of minutes so the UI snaps
/// as soon as the network comes back. Manual time is left alone.
/// </summary>
public sealed class TimeSyncMonitorService(
    IServiceScopeFactory scopes,
    ILiveNotifier live,
    ISystemStatusPublisher publisher,
    IOptions<TimeSyncOptions> options,
    ILogger<TimeSyncMonitorService> logger) : BackgroundService
{
    private bool _seen;
    private bool _wasSynced;
    private DateTimeOffset _serverUtc;
    private long _tick;

    public async Task<TimeSpan> CheckAsync(CancellationToken cancellationToken)
    {
        SystemTimeDto after;
        bool wasSynced;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var time = scope.ServiceProvider.GetRequiredService<ISystemTimeService>();
            var before = await time.GetAsync(cancellationToken);
            wasSynced = before.NtpSynced;
            after = before;
            if (before.NtpEnabled && !wasSynced)
            {
                await time.EnsureSyncAsync(cancellationToken);
                after = await time.GetAsync(cancellationToken);
            }
        }

        var tick = Environment.TickCount64;
        var becameSynced = after.NtpSynced && (!_seen ? !wasSynced : !_wasSynced || !wasSynced);
        var jump = false;
        if (_seen)
        {
            var elapsed = TimeSpan.FromMilliseconds(tick - _tick);
            var drifted = after.ServerUtc - _serverUtc;
            var limit = TimeSpan.FromSeconds(Math.Max(1, options.Value.ClockJumpSeconds));
            jump = (drifted - elapsed).Duration() > limit;
        }

        if (becameSynced || jump)
        {
            logger.LogInformation("Server clock changed (synced={Synced}, jump={Jump}). Broadcasting TimeUpdated.", after.NtpSynced, jump);
            await live.TimeAsync(after, cancellationToken);
            await publisher.PublishAsync(cancellationToken);
        }

        _seen = true;
        _wasSynced = after.NtpSynced;
        _serverUtc = after.ServerUtc;
        _tick = tick;
        var retry = after.NtpEnabled && !after.NtpSynced;
        var seconds = retry ? options.Value.RetrySeconds : options.Value.IntervalSeconds;
        return TimeSpan.FromSeconds(Math.Max(1, seconds));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = TimeSpan.FromSeconds(Math.Max(1, options.Value.RetrySeconds));
            try
            {
                delay = await CheckAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Time sync check failed.");
            }

            try
            {
                await Task.Delay(delay, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
