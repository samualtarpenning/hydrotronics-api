using Hydrotronics.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hydrotronics.Infrastructure.Hosting;

public sealed class RuntimeWatchService(
    IServiceScopeFactory scopes,
    IHostApplicationLifetime lifetime,
    ILogger<RuntimeWatchService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        lifetime.ApplicationStopping.Register(MarkCleanShutdown);
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await TouchAsync(stoppingToken);
        }
    }

    private async Task TouchAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
            var runtime = await db.ServerRuntime.FirstOrDefaultAsync(item => item.Id == 1, cancellationToken);
            if (runtime is null)
            {
                return;
            }

            runtime.LastSeenUtc = DateTimeOffset.UtcNow;
            runtime.CleanShutdown = false;
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Could not refresh the server heartbeat.");
        }
    }

    private void MarkCleanShutdown()
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
            var runtime = db.ServerRuntime.FirstOrDefault(item => item.Id == 1);
            if (runtime is null)
            {
                return;
            }

            runtime.CleanShutdown = true;
            runtime.LastSeenUtc = DateTimeOffset.UtcNow;
            db.SaveChanges();
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not record a clean shutdown.");
        }
    }
}
