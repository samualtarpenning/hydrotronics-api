using Hydrotronics.TimersService.Data;
using Hydrotronics.TimersService.Options;
using Hydrotronics.TimersService.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Hydrotronics.TimersService.Hosting;

public static class TimersDatabase
{
    public static string ResolvePath(IConfiguration configuration, string contentRoot)
    {
        var configured = configuration[$"{TimersServiceOptions.Section}:DatabasePath"];
        var path = string.IsNullOrWhiteSpace(configured) ? TimersServiceOptions.DefaultDatabasePath : configured.Trim();
        if (!Path.IsPathRooted(path))
        {
            path = Path.GetFullPath(Path.Combine(contentRoot, path));
        }

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        return path;
    }

    public static string ConnectionString(string databasePath)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            DefaultTimeout = 30
        };
        return builder.ToString();
    }

    public static async Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TimersDbContext>();
        await db.Database.EnsureCreatedAsync(cancellationToken);
        await using var connection = db.Database.GetDbConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;";
        await command.ExecuteNonQueryAsync(cancellationToken);
        await scope.ServiceProvider.GetRequiredService<SettingsService>().EnsureDefaultsAsync(cancellationToken);
        _ = scope.ServiceProvider.GetRequiredService<IOptions<TimersServiceOptions>>().Value;
    }
}
