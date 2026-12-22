using Hydrotronics.TimersService.Contracts;
using Hydrotronics.TimersService.Options;
using Hydrotronics.TimersService.Services;
using Microsoft.Extensions.Options;

namespace Hydrotronics.TimersService.Hosting;

public sealed class TimerEvaluationCache
{
    private TimerEvaluateDto? _latest;

    public TimerEvaluateDto? Latest => _latest;

    public void Store(TimerEvaluateDto value) => _latest = value;
}

public sealed class TimerEvaluationBackgroundService(
    IServiceScopeFactory scopes,
    TimerEvaluationCache cache,
    IOptions<TimersServiceOptions> options,
    ILogger<TimerEvaluationBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Clamp(options.Value.EvaluationIntervalSeconds, 1, 60));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var rules = scope.ServiceProvider.GetRequiredService<TimerRulesService>();
                var evaluated = await rules.EvaluateAsync(DateTimeOffset.UtcNow, stoppingToken);
                cache.Store(evaluated);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Timer evaluation loop failed.");
            }

            try
            {
                await Task.Delay(interval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
