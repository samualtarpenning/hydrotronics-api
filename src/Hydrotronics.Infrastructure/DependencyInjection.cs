using System.Net;
using Hydrotronics.Application.AirQuality;
using Hydrotronics.Application.Devices;
using Hydrotronics.Application.Status;
using Hydrotronics.Application.Time;
using Hydrotronics.Infrastructure.Camera;
using Hydrotronics.Infrastructure.Devices;
using Hydrotronics.Infrastructure.Hosting;
using Hydrotronics.Infrastructure.Options;
using Hydrotronics.Infrastructure.Persistence;
using Hydrotronics.Infrastructure.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Polly;

namespace Hydrotronics.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddHydrotronics(this IServiceCollection services, IConfiguration configuration, string contentRoot)
    {
        services.Configure<HydrotronicsOptions>(options =>
        {
            configuration.GetSection(HydrotronicsOptions.LegacySection).Bind(options);
            configuration.GetSection(HydrotronicsOptions.Section).Bind(options);
        });
        services.Configure<AuthOptions>(configuration.GetSection(AuthOptions.Section));
        services.Configure<HostMetricsOptions>(configuration.GetSection(HostMetricsOptions.Section));
        var hydro = HydrotronicsOptions.Bind(configuration);
        var hostMetrics = configuration.GetSection(HostMetricsOptions.Section).Get<HostMetricsOptions>() ?? new HostMetricsOptions();
        var sqlite = SqliteDatabase.Resolve(configuration, contentRoot);
        var path = new SqliteConnectionStringBuilder(sqlite).DataSource;
        services.AddSingleton(new DataPaths(path));
        services.AddDbContext<HydrotronicsDbContext>(options =>
            options.UseSqlite(sqlite, sqliteOptions => sqliteOptions.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery)));
        services.AddSingleton(new ServiceHealthTracker(hydro.LoopEnabled));
        services.AddSingleton(new DiscoveryInbox(hydro.DiscoveryEnabled));
        services.AddSingleton<GrowSync>();
        services.AddSingleton<LoopCadence>();
        services.AddSingleton<LiveReadingStore>();
        services.AddSingleton<HostMetricsState>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ProcessBoot>();
        services.AddSingleton<IClockTrust, SystemClockTrust>();
        services.Configure<TimeSyncOptions>(configuration.GetSection(TimeSyncOptions.Section));
        services.Configure<CameraOptions>(configuration.GetSection(CameraOptions.Section));
        services.AddSingleton<AirQualitySmoothingService>();
        services.AddSingleton<IFfmpegLocator, PathFfmpegLocator>();
        services.AddScoped<ICameraFrameSource, CameraFrameSource>();
        services.AddScoped<CameraCaptureService>();
        services.AddHttpClient("camera-snapshot", client => client.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(sp => CameraHttpHandler(sp));
        services.AddHttpClient("camera-stream", client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(sp => CameraHttpHandler(sp));
        var timeHelper = configuration["Hydrotronics:TimeHelperPath"];
        if (string.IsNullOrWhiteSpace(timeHelper))
        {
            timeHelper = configuration["Hydroponics:TimeHelperPath"];
        }

        var timeHelperPath = string.IsNullOrWhiteSpace(timeHelper) ? HydrotronicsOsClock.DefaultPath : timeHelper.Trim();
        services.AddSingleton<IOsClock>(sp => new HydrotronicsOsClock(
            timeHelperPath,
            sp.GetRequiredService<ILogger<HydrotronicsOsClock>>()));
        services.AddScoped<ISystemTimeService, SystemTimeService>();
        if (hydro.IsSimulated)
        {
            services.AddSingleton<IDeviceGateway, SimulatedDeviceGateway>();
        }
        else
        {
            services.AddHttpClient<IDeviceGateway, Esp8266Client>(client => client.Timeout = Timeout.InfiniteTimeSpan)
                .AddStandardResilienceHandler(options =>
                {
                    var attempt = TimeSpan.FromSeconds(Math.Clamp(hydro.HttpTimeoutSeconds, 1, 10));
                    options.AttemptTimeout.Timeout = attempt;
                    options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(20);
                    options.Retry.MaxRetryAttempts = 2;
                    options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(30);
                    // An empty 500 from GET /api/status is how Samual's board says the route
                    // is not implemented. Retrying it on every poll treats a missing route as
                    // a down board and can open the shared circuit, which then blocks /getdata.
                    // 500 and 501 on other paths, including relay commands, stay transient.
                    options.Retry.ShouldHandle = args => new ValueTask<bool>(IsDeviceTransportFailure(args.Outcome, args.Context));
                    options.CircuitBreaker.ShouldHandle = args => new ValueTask<bool>(IsDeviceTransportFailure(args.Outcome, args.Context));
                });
        }

        services.AddHttpClient<FlaskHostMetricsClient>(client =>
        {
            client.BaseAddress = new Uri(hostMetrics.BaseUrl.TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(Math.Clamp(hostMetrics.TimeoutSeconds, 1, 5));
        });
        services.AddSingleton<NativeHostMetricsCollector>();
        services.AddScoped<GrowService>();
        services.AddScoped<SystemStatusBuilder>();
        services.AddScoped<ISystemStatusSource>(sp => sp.GetRequiredService<SystemStatusBuilder>());
        services.AddSingleton<StatusPublisher>();
        services.AddSingleton<ISystemStatusPublisher>(sp => sp.GetRequiredService<StatusPublisher>());
        services.AddHostedService<TimeSyncMonitorService>();
        services.AddHostedService<RuntimeWatchService>();
        services.AddHostedService<GrowLoopService>();
        services.AddHostedService<HostMetricsLoop>();
        services.AddHostedService<DiscoveryListener>();
        services.AddHostedService<CameraCaptureWorker>();
        return services;
    }

    private static HttpClientHandler CameraHttpHandler(IServiceProvider services)
    {
        var camera = services.GetRequiredService<Microsoft.Extensions.Options.IOptions<CameraOptions>>().Value;
        var handler = new HttpClientHandler();
        if (camera.HasCredentials)
        {
            handler.Credentials = new NetworkCredential(camera.Username, camera.Password);
            handler.PreAuthenticate = false;
        }

        return handler;
    }

    private static bool IsDeviceTransportFailure(Outcome<HttpResponseMessage> outcome, ResilienceContext context)
    {
        if (outcome.Result?.StatusCode is HttpStatusCode.InternalServerError or HttpStatusCode.NotImplemented
            && context.GetRequestMessage()?.RequestUri?.AbsolutePath == "/api/status")
        {
            return false;
        }

        return HttpClientResiliencePredicates.IsTransient(outcome);
    }
}

public static class SqliteDatabase
{
    public const string ConnectionName = "Hydrotronics";
    public const string LegacyConnectionName = "Hydroponics";
    public const string DefaultDataSource = "data/hydrotronics.db";

    public static string Resolve(IConfiguration configuration, string contentRoot)
    {
        var configured = configuration.GetConnectionString(ConnectionName)
            ?? configuration.GetConnectionString(LegacyConnectionName);
        var raw = string.IsNullOrWhiteSpace(configured) ? $"Data Source={DefaultDataSource}" : configured;
        return Open(raw, contentRoot);
    }

    public static string Open(string connectionString, string contentRoot)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString);
        if (!Path.IsPathRooted(builder.DataSource))
        {
            builder.DataSource = Path.GetFullPath(Path.Combine(contentRoot, builder.DataSource));
        }

        builder.DataSource = AdoptLegacyFile(builder.DataSource);
        var directory = Path.GetDirectoryName(builder.DataSource);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        builder.Mode = SqliteOpenMode.ReadWriteCreate;
        builder.Cache = SqliteCacheMode.Shared;
        builder.DefaultTimeout = 30;
        return builder.ToString();
    }

    public static string AdoptLegacyFile(string path)
    {
        if (File.Exists(path))
        {
            return path;
        }

        foreach (var legacy in LegacyCandidates(path))
        {
            if (!File.Exists(legacy))
            {
                continue;
            }

            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            try
            {
                MoveWithSidecars(legacy, path);
                Console.WriteLine($"Hydrotronics moved the existing database from {legacy} to {path}.");
                return path;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Hydrotronics could not move {legacy} to {path}: {ex.Message}. Opening the existing file.");
                return legacy;
            }
        }

        return path;
    }

    public static IEnumerable<string> LegacyCandidates(string path)
    {
        var file = Path.GetFileName(path);
        var directory = Path.GetDirectoryName(path);
        if (directory is null || !file.Equals("hydrotronics.db", StringComparison.OrdinalIgnoreCase))
        {
            yield break;
        }

        yield return Path.Combine(directory, "hydroponics.db");
        var parent = Path.GetDirectoryName(directory);
        if (parent is not null && Path.GetFileName(directory).Equals("hydrotronics", StringComparison.OrdinalIgnoreCase))
        {
            yield return Path.Combine(parent, "hydroponics", "hydroponics.db");
        }
    }

    private static void MoveWithSidecars(string source, string destination)
    {
        File.Move(source, destination);
        foreach (var suffix in new[] { "-wal", "-shm" })
        {
            var from = source + suffix;
            if (File.Exists(from))
            {
                File.Move(from, destination + suffix);
            }
        }
    }
}
