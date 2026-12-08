using HydrotronicsApi.Garden;
using HydrotronicsApi.Mqtt;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace HydrotronicsApi.Tests;

public class GardenApiFactory : WebApplicationFactory<Program>
{
    public string DatabasePath { get; } = Path.Combine(
        Path.GetTempPath(),
        "hydro-api-tests",
        Guid.NewGuid().ToString("N"),
        "garden.db");

    protected virtual bool MqttEnabled => false;

    protected virtual int MqttPort => 1883;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var directory = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        builder.UseEnvironment("Testing");
        builder.ConfigureServices(services =>
        {
            services.PostConfigure<GardenOptions>(options =>
            {
                options.DatabasePath = DatabasePath;
                options.Simulate = false;
            });
            services.PostConfigure<MqttOptions>(options =>
            {
                options.Enabled = MqttEnabled;
                options.Host = "127.0.0.1";
                options.Port = MqttPort;
            });
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        var directory = Path.GetDirectoryName(DatabasePath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            return;

        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

public sealed class MqttDownFactory : GardenApiFactory
{
    protected override bool MqttEnabled => true;

    protected override int MqttPort => 18830;
}
