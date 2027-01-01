using System.Text.Json;
using System.Text.Json.Serialization;
using Hydrotronics.Api.Auth;
using Hydrotronics.Api.Realtime;
using Hydrotronics.Api.Timers;
using Hydrotronics.Api.Updates;
using Microsoft.AspNetCore.SignalR;
using Hydrotronics.Application.Contracts;
using Hydrotronics.Application.Exceptions;
using Hydrotronics.Application.Updates;
using Hydrotronics.Application.Notifications;
using Hydrotronics.Infrastructure;
using Hydrotronics.Infrastructure.Options;
using Hydrotronics.Infrastructure.Persistence;
using Hydrotronics.Infrastructure.Seed;
using Hydrotronics.Infrastructure.Services;
using Hydrotronics.Infrastructure.Updates;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Serilog;

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog((context, configuration) => configuration.ReadFrom.Configuration(context.Configuration));
builder.Services.AddHydrotronics(builder.Configuration, builder.Environment.ContentRootPath);
builder.Services.AddHydrotronicsUpdates(builder.Environment.ContentRootPath);
builder.AddTimersBridge();
builder.Services.AddSignalR(LiveHubTimeouts.Apply)
    .AddHubOptions<LiveHub>(options => LiveHubTimeouts.Apply(options))
    .AddJsonProtocol(options => ConfigureJson(options.PayloadSerializerOptions));
builder.Services.AddSingleton<ILiveNotifier, SignalRLiveNotifier>();
builder.Services.AddControllers()
    .ConfigureTimersParts(builder.Configuration)
    .AddJsonOptions(options => ConfigureJson(options.JsonSerializerOptions));
builder.Services.ConfigureHttpJsonOptions(options => ConfigureJson(options.SerializerOptions));
builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks().AddDbContextCheck<HydrotronicsDbContext>("database");
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo { Title = "Hydrotronics", Version = "v1" });
    options.AddSecurityDefinition(ApiKeySecurityOperationFilter.ApiKeyScheme, new OpenApiSecurityScheme
    {
        Name = ApiText.FrontendKeyHeader,
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Description = "Frontend API key for /api routes other than device heartbeat and readings"
    });
    options.AddSecurityDefinition(ApiKeySecurityOperationFilter.DeviceKeyScheme, new OpenApiSecurityScheme
    {
        Name = ApiText.DeviceKeyHeader,
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Description = "Device key for POST /api/devices/{id}/heartbeat and POST /api/devices/{id}/readings"
    });
    options.OperationFilter<ApiKeySecurityOperationFilter>();
    options.OperationFilter<Hydrotronics.TimersService.Auth.TimersOpenApiOperationFilter>();
});

var app = builder.Build();
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
    await db.Database.MigrateAsync();
    await using var connection = db.Database.GetDbConnection();
    await connection.OpenAsync();
    await using var command = connection.CreateCommand();
    command.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;";
    await command.ExecuteNonQueryAsync();
    var hydro = scope.ServiceProvider.GetRequiredService<IOptions<HydrotronicsOptions>>().Value;
    await DatabaseSeeder.SeedAsync(db, hydro, DateTimeOffset.UtcNow, CancellationToken.None);
    var repairLogger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Hydrotronics.DeviceDataRepair");
    await DeviceDataRepair.RepairAsync(db, repairLogger, DateTimeOffset.UtcNow, CancellationToken.None);
    var reports = scope.ServiceProvider.GetRequiredService<ReportsService>();
    await reports.EnsureStageHistoryAsync(CancellationToken.None);
    var backfilled = await reports.BackfillMq135HourlyAsync(CancellationToken.None);
    var captureLogger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Hydrotronics.Reports");
    captureLogger.LogInformation("{Summary}. MQ135 hourly backfill wrote {Count} rows.", await reports.CaptureSummaryAsync(CancellationToken.None), backfilled);
}
await app.InitializeTimersBridgeAsync();
await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<GrowService>().RehydrateAsync(CancellationToken.None);
}

app.UseExceptionHandler(handler => handler.Run(async context =>
{
    var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    if (error is UpdateProblemException update)
    {
        await Results.Problem(
            type: UpdateCodes.ProblemType(update.Code),
            title: UpdateCodes.Title(update.Code),
            detail: update.Message,
            statusCode: update.Status,
            instance: context.Request.Path,
            extensions: new Dictionary<string, object?>
            {
                ["code"] = update.Code,
                ["target"] = update.Target,
                ["jobId"] = update.JobId
            }).ExecuteAsync(context);
        return;
    }

    if (TimersBridge.IsTimersException(error))
    {
        await Hydrotronics.TimersService.Hosting.TimersExceptionHandling.WriteAsync(context, error!, app.Logger);
        return;
    }

    var (status, title) = error switch
    {
        NotFoundException => (StatusCodes.Status404NotFound, "Not found"),
        ConflictException => (StatusCodes.Status409Conflict, "Conflict"),
        AppValidationException => (StatusCodes.Status400BadRequest, "Invalid request"),
        BadGatewayException => (StatusCodes.Status502BadGateway, "Device command failed"),
        _ => (StatusCodes.Status500InternalServerError, "Server error")
    };
    if (status == StatusCodes.Status500InternalServerError)
    {
        app.Logger.LogError(error, "Unhandled request error.");
    }

    var detail = status == StatusCodes.Status500InternalServerError
        ? ServerErrorDetail(error)
        : error?.Message;
    await Results.Problem(title: title, detail: detail, statusCode: status).ExecuteAsync(context);
}));
app.UseMiddleware<Hydrotronics.TimersService.Hosting.TimersExceptionMiddleware>();
app.UseMiddleware<ApiKeyMiddleware>();
app.UseMiddleware<UpdatesSettingsMiddleware>();
app.UseTimersBridge();
if (app.Configuration.GetValue("Swagger:Enabled", true))
{
    app.UseSwagger();
    app.UseSwaggerUI(options => options.SwaggerEndpoint("/swagger/v1/swagger.json", "Hydrotronics v1"));
}

app.MapGet("/", () => Results.Redirect("/swagger"));
app.MapHealthChecks("/health");
app.MapControllers();
app.MapHub<LiveHub>("/hubs/live");
app.Run();

static void ConfigureJson(JsonSerializerOptions options)
{
    options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
    options.Converters.Add(new UtcDateTimeOffsetConverter());
}

static string ServerErrorDetail(Exception? error)
{
    if (error is null)
    {
        return "The request failed.";
    }

    var message = string.IsNullOrWhiteSpace(error.Message) ? "The request failed." : error.Message.Trim();
    return $"{error.GetType().Name}: {message}";
}

public partial class Program;

file sealed class UtcDateTimeOffsetConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => reader.GetDateTimeOffset();

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToUniversalTime().UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture));
}
