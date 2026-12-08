using System.Text;
using HydrotronicsApi.Garden;
using Microsoft.Extensions.Options;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;

namespace HydrotronicsApi.Mqtt;

/// <summary>
/// Talks to Mosquitto on this Pi. A missing broker is logged and retried.
/// HTTP keeps serving the garden either way.
/// </summary>
public sealed class MqttGardenClient : BackgroundService
{
    private readonly GardenEngine _garden;
    private readonly MqttOptions _options;
    private readonly ILogger<MqttGardenClient> _logger;
    private readonly SemaphoreSlim _publishLock = new(1, 1);
    private IMqttClient? _client;

    public MqttGardenClient(GardenEngine garden, IOptions<MqttOptions> options, ILogger<MqttGardenClient> logger)
    {
        _garden = garden;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("MQTT is disabled. Pump and light commands stay in SQLite.");
            return;
        }

        _garden.PumpChanged += OnPumpChanged;
        _garden.LightChanged += OnLightChanged;
        _logger.LogInformation(
            "MQTT client aimed at {Host}:{Port}. The API stays up when the broker is down.",
            _options.Host,
            _options.Port);

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RunSession(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        "MQTT broker at {Host}:{Port} is not available ({Reason}). The garden API is still serving. Retrying in 5s.",
                        _options.Host,
                        _options.Port,
                        ex.InnerException?.Message ?? ex.Message);
                    _logger.LogDebug(ex, "MQTT connect failed.");
                    if (!await Delay(TimeSpan.FromSeconds(5), stoppingToken))
                        break;
                }
            }
        }
        finally
        {
            _garden.PumpChanged -= OnPumpChanged;
            _garden.LightChanged -= OnLightChanged;
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        var client = _client;
        if (client is { IsConnected: true })
        {
            try
            {
                var factory = new MqttFactory();
                var disconnect = factory.CreateClientDisconnectOptionsBuilder().Build();
                await client.DisconnectAsync(disconnect, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "MQTT disconnect did not complete.");
            }
        }

        await base.StopAsync(cancellationToken);
    }

    private async Task RunSession(CancellationToken stoppingToken)
    {
        var factory = new MqttFactory();
        var client = factory.CreateMqttClient();
        _client = client;
        try
        {
            var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            client.DisconnectedAsync += _ =>
            {
                disconnected.TrySetResult();
                return Task.CompletedTask;
            };
            client.ApplicationMessageReceivedAsync += args =>
            {
                HandleIncoming(args);
                return Task.CompletedTask;
            };

            var connect = factory.CreateClientOptionsBuilder()
                .WithTcpServer(_options.Host, _options.Port)
                .WithClientId(string.IsNullOrWhiteSpace(_options.ClientId) ? "hydrotronics-api" : _options.ClientId)
                .WithTimeout(TimeSpan.FromSeconds(5))
                .WithCleanSession()
                .Build();

            await client.ConnectAsync(connect, stoppingToken);
            _logger.LogInformation("MQTT connected to {Host}:{Port}.", _options.Host, _options.Port);

            var prefix = MqttMessages.Normalize(_options.TopicPrefix);
            var subscribe = factory.CreateSubscribeOptionsBuilder()
                .WithTopicFilter($"{prefix}/tower/#", MqttQualityOfServiceLevel.AtLeastOnce)
                .WithTopicFilter($"{prefix}/reservoir/level", MqttQualityOfServiceLevel.AtLeastOnce)
                .WithTopicFilter($"{prefix}/reservoir/heartbeat", MqttQualityOfServiceLevel.AtLeastOnce)
                .WithTopicFilter($"{prefix}/reservoir/status", MqttQualityOfServiceLevel.AtLeastOnce)
                .WithTopicFilter($"{prefix}/lights/state", MqttQualityOfServiceLevel.AtLeastOnce)
                .WithTopicFilter($"{prefix}/lights/heartbeat", MqttQualityOfServiceLevel.AtLeastOnce)
                .WithTopicFilter($"{prefix}/lights/status", MqttQualityOfServiceLevel.AtLeastOnce)
                .WithTopicFilter($"{prefix}/lights/+/state", MqttQualityOfServiceLevel.AtLeastOnce)
                .Build();
            await client.SubscribeAsync(subscribe, stoppingToken);
            await PublishSnapshot(client, stoppingToken);

            var finished = await Task.WhenAny(disconnected.Task, Task.Delay(Timeout.Infinite, stoppingToken));
            await finished;
            if (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogWarning("MQTT connection to {Host}:{Port} dropped. Retrying.", _options.Host, _options.Port);
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
        }
        finally
        {
            if (ReferenceEquals(_client, client))
                _client = null;

            client.Dispose();
        }
    }

    private void HandleIncoming(MqttApplicationMessageReceivedEventArgs args)
    {
        try
        {
            var message = args.ApplicationMessage;
            var payload = PayloadText(message);
            var update = MqttMessages.Parse(message.Topic, payload, _options.TopicPrefix);
            if (update.NodeId is null)
                return;

            var now = DateTimeOffset.UtcNow;
            var applied = false;
            if (update.Moisture is not null)
            {
                _garden.ApplyTowerMoisture(update.Moisture, now);
                applied = true;
            }

            if (update.ReservoirPercent is double percent)
            {
                _garden.ApplyReservoirLevel(percent, now);
                applied = true;
            }

            if (update.Lights is not null)
            {
                _garden.ApplyLights(update.Lights, now);
                applied = true;
            }

            if (!applied)
                _garden.NoteNode(update.NodeId, now);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Ignored an MQTT message on {Topic}.", args.ApplicationMessage.Topic);
        }
    }

    private void OnPumpChanged(string? levelId) => _ = Task.Run(() => PublishPump(levelId));

    private void OnLightChanged(string levelId, bool on) => _ = Task.Run(() => PublishLight(levelId, on));

    private async Task PublishPump(string? levelId)
    {
        try
        {
            var client = _client;
            if (client is not { IsConnected: true })
                return;

            var command = MqttMessages.PumpCommand(_options.TopicPrefix, levelId);
            await Publish(client, command, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Pump command is stored locally. MQTT publish did not complete.");
        }
    }

    private async Task PublishLight(string levelId, bool on)
    {
        try
        {
            var client = _client;
            if (client is not { IsConnected: true })
                return;

            var command = MqttMessages.LightCommand(_options.TopicPrefix, levelId, on);
            await Publish(client, command, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Light command is stored locally. MQTT publish did not complete.");
        }
    }

    private async Task PublishSnapshot(IMqttClient client, CancellationToken cancellationToken)
    {
        await _publishLock.WaitAsync(cancellationToken);
        try
        {
            if (!client.IsConnected)
                return;

            var snapshot = _garden.Snapshot();
            var pumpLevelId = snapshot.Reservoir.PumpOn
                ? snapshot.Levels.FirstOrDefault(level => level.Watering)?.Id
                : null;
            await client.PublishAsync(
                Build(MqttMessages.PumpCommand(_options.TopicPrefix, pumpLevelId)),
                cancellationToken);
            foreach (var level in snapshot.Levels)
            {
                await client.PublishAsync(
                    Build(MqttMessages.LightCommand(_options.TopicPrefix, level.Id, level.LightOn)),
                    cancellationToken);
            }
        }
        finally
        {
            _publishLock.Release();
        }
    }

    private async Task Publish(IMqttClient client, (string Topic, string Payload) command, CancellationToken cancellationToken)
    {
        await _publishLock.WaitAsync(cancellationToken);
        try
        {
            if (!client.IsConnected)
                return;

            await client.PublishAsync(Build(command), cancellationToken);
        }
        finally
        {
            _publishLock.Release();
        }
    }

    private static MqttApplicationMessage Build((string Topic, string Payload) command) =>
        new MqttApplicationMessageBuilder()
            .WithTopic(command.Topic)
            .WithPayload(command.Payload)
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .WithRetainFlag(true)
            .Build();

    private static string PayloadText(MqttApplicationMessage message)
    {
        var segment = message.PayloadSegment;
        if (segment.Count == 0)
            return "";

        return Encoding.UTF8.GetString(segment.AsSpan());
    }

    private static async Task<bool> Delay(TimeSpan delay, CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(delay, stoppingToken);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
