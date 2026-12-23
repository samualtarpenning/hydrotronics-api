using Hydrotronics.Application.Updates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hydrotronics.Infrastructure.Updates;

public sealed class UpdateStartupService(UpdateCoordinator coordinator, ILogger<UpdateStartupService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await coordinator.RecoverAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Update job recovery failed.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => coordinator.StopAsync(cancellationToken);
}

public sealed class UpdateAutoCheckService(UpdateCoordinator coordinator, ILogger<UpdateAutoCheckService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                await coordinator.RunDueAutoCheckAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Automatic update check failed.");
            }
        }
    }
}

public static class UpdatesServiceCollection
{
    public static IServiceCollection AddHydrotronicsUpdates(this IServiceCollection services, string contentRoot)
    {
        services.AddOptions<UpdatesOptions>().BindConfiguration(UpdatesOptions.Section);
        services.AddSingleton(sp => new UpdatePaths(sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<UpdatesOptions>>(), contentRoot));
        services.AddSingleton<UpdateJobStore>();
        services.AddSingleton<UpdateSettingsStore>();
        services.AddSingleton<UpdateInventoryStore>();
        services.AddHttpClient(GitHubReleaseClient.ClientName, GitHubReleaseClient.Configure);
        services.AddHttpClient(HttpLanProbe.ClientName, client => client.Timeout = TimeSpan.FromSeconds(3));
        services.AddSingleton<IGitHubReleaseClient>(sp =>
        {
            var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<UpdatesOptions>>().Value;
            return options.AllowGitHub
                ? ActivatorUtilities.CreateInstance<GitHubReleaseClient>(sp)
                : new DisabledGitHubReleaseClient();
        });
        services.AddSingleton<ILanProbe, HttpLanProbe>();
        services.AddSingleton<IKioskClient, SshKioskClient>();
        services.AddSingleton<IUpdateHelper, SystemdUpdateHelper>();
        services.AddScoped<UpdateSafetyProbe>();
        services.AddSingleton<UpdateCoordinator>();
        services.AddHostedService<UpdateStartupService>();
        services.AddHostedService<UpdateAutoCheckService>();
        return services;
    }
}
