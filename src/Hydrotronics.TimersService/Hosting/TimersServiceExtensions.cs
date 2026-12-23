using Hydrotronics.TimersService.Data;
using Hydrotronics.TimersService.Options;
using Hydrotronics.TimersService.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace Hydrotronics.TimersService.Hosting;

public static class TimersServiceExtensions
{
    public static IServiceCollection AddHydrotronicsTimers(this IServiceCollection services, IConfiguration configuration, string contentRoot)
    {
        services.Configure<TimersServiceOptions>(configuration.GetSection(TimersServiceOptions.Section));
        services.Configure<TimersAuthOptions>(configuration.GetSection(TimersAuthOptions.Section));
        services.AddDbContext<TimersDbContext>((sp, options) =>
        {
            var current = sp.GetRequiredService<IConfiguration>();
            var environment = sp.GetRequiredService<IHostEnvironment>();
            var path = TimersDatabase.ResolvePath(current, environment.ContentRootPath);
            options.UseSqlite(TimersDatabase.ConnectionString(path));
        });
        services.AddScoped<SettingsService>();
        services.AddScoped<TimerRulesService>();
        services.AddSingleton<IActuatorCatalog, SeededActuatorCatalog>();
        services.AddSingleton<IManualOverrideCatalog, EmptyManualOverrideCatalog>();
        services.AddSingleton<ITimerRulesChangeSink, NullTimerRulesChangeSink>();
        services.AddSingleton<TimerRulesVersion>();
        services.AddSingleton<TimerEvaluationCache>();
        services.AddHostedService<TimerEvaluationBackgroundService>();
        services.AddHealthChecks().AddDbContextCheck<TimersDbContext>("timers-database");
        return services;
    }

    public static IMvcBuilder AddHydrotronicsTimersControllers(this IMvcBuilder builder)
        => builder.AddApplicationPart(typeof(Controllers.TimerRulesController).Assembly);
}
