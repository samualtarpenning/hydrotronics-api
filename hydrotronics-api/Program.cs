using System.Text.Json;
using HydrotronicsApi.Data;
using HydrotronicsApi.Garden;
using HydrotronicsApi.Mqtt;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<GardenOptions>(builder.Configuration.GetSection(GardenOptions.Section));
builder.Services.Configure<MqttOptions>(builder.Configuration.GetSection(MqttOptions.Section));

builder.Services.AddSingleton(sp =>
{
    var env = sp.GetRequiredService<IHostEnvironment>();
    var options = sp.GetRequiredService<IOptions<GardenOptions>>().Value;
    var path = GardenPaths.Resolve(env.ContentRootPath, options.DatabasePath);
    return new GardenEngine(options, path);
});
builder.Services.AddHostedService<GardenSimulationService>();
builder.Services.AddSingleton<MqttGardenClient>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<MqttGardenClient>());

builder.Services.AddControllers().AddJsonOptions(options =>
{
    options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.JsonSerializerOptions.PropertyNameCaseInsensitive = true;
    options.JsonSerializerOptions.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never;
});

if (!builder.Environment.IsEnvironment("Testing"))
{
    var urls = builder.Configuration["urls"];
    if (string.IsNullOrWhiteSpace(urls))
        builder.WebHost.UseUrls("http://0.0.0.0:5080");
}

var app = builder.Build();

var startupLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("HydrotronicsApi");
var engine = app.Services.GetRequiredService<GardenEngine>();
startupLogger.LogInformation(
    "Garden API ready for the kiosk on port 5080. Database {DatabasePath}.",
    engine.DatabasePath);

app.MapControllers();
app.Run();

public partial class Program;
