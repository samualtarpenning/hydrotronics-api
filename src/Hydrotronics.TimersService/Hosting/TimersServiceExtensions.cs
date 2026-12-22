using Hydrotronics.TimersService.Data;
using Hydrotronics.TimersService.Options;
using Hydrotronics.TimersService.Services;
using Microsoft.EntityFrameworkCore;

namespace Hydrotronics.TimersService.Hosting;

public static class TimersServiceExtensions
{
    public static IServiceCollection AddHydrotronicsTimers(this IServiceCollection services, IConfiguration configuration, string contentRoot)
    {
        services.Configure<TimersServiceOptions>(configuration.GetSection(TimersServiceOptions.Section));
        services.Configure<TimersAuthOptions>(configuration.GetSection(TimersAuthOptions.Section));
        var path = TimersDatabase.ResolvePath(configuration, contentRoot);
        services.AddDbContext<TimersDbContext>(options => options.UseSqlite(TimersDatabase.ConnectionString(path)));
        services.AddScoped<SettingsService>();
        services.AddScoped<TimerRulesService>();
        services.AddSingleton<TimerEvaluationCache>();
        services.AddHostedService<TimerEvaluationBackgroundService>();
        services.AddHealthChecks().AddDbContextCheck<TimersDbContext>("timers-database");
        return services;
    }

    public static IMvcBuilder AddHydrotronicsTimersControllers(this IMvcBuilder builder)
        => builder.AddApplicationPart(typeof(Controllers.TimerRulesController).Assembly);
}
