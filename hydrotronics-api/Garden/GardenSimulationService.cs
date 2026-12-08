using Microsoft.Extensions.Options;

namespace HydrotronicsApi.Garden;

public sealed class GardenSimulationService : BackgroundService
{
    private readonly GardenEngine _garden;
    private readonly GardenOptions _options;
    private readonly ILogger<GardenSimulationService> _logger;

    public GardenSimulationService(
        GardenEngine garden,
        IOptions<GardenOptions> options,
        ILogger<GardenSimulationService> logger)
    {
        _garden = garden;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Simulate)
            return;

        var seconds = _options.SimulationIntervalSeconds < 0.2 ? 0.2 : _options.SimulationIntervalSeconds;
        _logger.LogInformation(
            "No boards are required yet. Moisture and the reservoir drift every {Seconds:0.#}s until an ESP8266 reports.",
            seconds);

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(seconds));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                _garden.TickSimulation(DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        if (_options.Simulate)
            _garden.PersistReadings(DateTimeOffset.UtcNow);

        return base.StopAsync(cancellationToken);
    }
}
