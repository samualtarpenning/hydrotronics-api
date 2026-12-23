using Hydrotronics.Application.Contracts;
using Hydrotronics.Application.Notifications;
using Hydrotronics.Application.Status;
using Hydrotronics.Application.Time;
using Hydrotronics.Application.Updates;
using Microsoft.AspNetCore.SignalR;

namespace Hydrotronics.Api.Realtime;

public sealed class LiveHub(ISystemTimeService time, ISystemStatusSource status, ILogger<LiveHub> logger) : Hub
{
    public override async Task OnConnectedAsync()
    {
        try
        {
            var snapshot = await time.GetAsync(Context.ConnectionAborted);
            await Clients.Caller.SendAsync("TimeUpdated", snapshot, Context.ConnectionAborted);
        }
        catch (Exception ex) when (!Context.ConnectionAborted.IsCancellationRequested)
        {
            logger.LogWarning(ex, "TimeUpdated was not sent to the connecting client.");
        }

        try
        {
            var system = await status.BuildAsync(Context.ConnectionAborted);
            await Clients.Caller.SendAsync("SystemStatusUpdated", system, Context.ConnectionAborted);
        }
        catch (Exception ex) when (!Context.ConnectionAborted.IsCancellationRequested)
        {
            logger.LogWarning(ex, "SystemStatusUpdated was not sent to the connecting client.");
        }

        await base.OnConnectedAsync();
    }
}

public sealed class SignalRLiveNotifier(IHubContext<LiveHub> hub, ILogger<SignalRLiveNotifier> logger) : ILiveNotifier
{
    public Task ReadingsAsync(IReadOnlyList<ReadingDto> readings, CancellationToken cancellationToken)
        => SendAsync("ReadingsReceived", readings, cancellationToken);

    public Task ActuatorAsync(ActuatorDto actuator, CancellationToken cancellationToken)
        => SendAsync("ActuatorStateChanged", actuator, cancellationToken);

    public Task DeviceAsync(DeviceDto device, CancellationToken cancellationToken)
        => SendAsync("DeviceStatusChanged", device, cancellationToken);

    public Task AlertAsync(AlertDto alert, CancellationToken cancellationToken)
        => SendAsync("AlertRaised", alert, cancellationToken);

    public Task TimersAsync(IReadOnlyList<TimerDto> timers, CancellationToken cancellationToken)
        => SendAsync("TimersUpdated", timers, cancellationToken);

    public Task TimersUpdatedAsync(IReadOnlyList<TimerDto> timers, long rulesVersion, IReadOnlyList<Guid> changedRuleIds, CancellationToken cancellationToken)
        => SendTimersUpdatedAsync(timers, rulesVersion, changedRuleIds, cancellationToken);

    private async Task SendTimersUpdatedAsync(IReadOnlyList<TimerDto> timers, long rulesVersion, IReadOnlyList<Guid> changedRuleIds, CancellationToken cancellationToken)
    {
        try
        {
            await hub.Clients.All.SendAsync("TimersUpdated", timers, new { rulesVersion, changedRuleIds }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Live event {Event} was not delivered. Polling and later broadcasts continue.", "TimersUpdated");
        }
    }

    public Task SystemStatusAsync(SystemStatusDto status, CancellationToken cancellationToken)
        => SendAsync("SystemStatusUpdated", status, cancellationToken);

    public Task TimeAsync(SystemTimeDto time, CancellationToken cancellationToken)
        => SendAsync("TimeUpdated", time, cancellationToken);

    public Task LatchesAsync(IReadOnlyList<SafetyLatchDto> latches, CancellationToken cancellationToken)
        => SendAsync("LatchesUpdated", latches, cancellationToken);

    public Task RestartAsync(RestartEventDto restart, CancellationToken cancellationToken)
        => SendAsync("RestartRecorded", restart, cancellationToken);

    public Task CameraStillAsync(CameraStillDto still, CancellationToken cancellationToken)
        => SendAsync("CameraStillCaptured", still, cancellationToken);

    public Task UpdateProgressAsync(UpdateProgressEventDto progress, CancellationToken cancellationToken)
        => SendAsync("UpdateProgress", progress, cancellationToken);

    public Task UpdateJobCompletedAsync(UpdateJobCompletedEventDto completed, CancellationToken cancellationToken)
        => SendAsync("UpdateJobCompleted", completed, cancellationToken);

    public Task UpdatesAvailableAsync(UpdatesAvailableEventDto available, CancellationToken cancellationToken)
        => SendAsync("UpdatesAvailable", available, cancellationToken);

    private async Task SendAsync(string name, object payload, CancellationToken cancellationToken)
    {
        try
        {
            await hub.Clients.All.SendAsync(name, payload, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Live event {Event} was not delivered. Polling and later broadcasts continue.", name);
        }
    }
}

/// <summary>
/// Server-side SignalR timings for <c>/hubs/live</c>.
/// The Pi was dropping the Avalonia client with <c>Server timeout (30000.00ms)</c>,
/// which is the old 30-second default. Keepalives go out every 15 seconds.
/// The server waits 60 seconds (four keepalives) before it decides a client is gone,
/// and the handshake may take 30 seconds on a busy LAN.
/// </summary>
public static class LiveHubTimeouts
{
    public static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan ClientTimeoutInterval = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(30);

    public static void Apply(HubOptions options)
    {
        options.KeepAliveInterval = KeepAliveInterval;
        options.ClientTimeoutInterval = ClientTimeoutInterval;
        options.HandshakeTimeout = HandshakeTimeout;
    }
}
