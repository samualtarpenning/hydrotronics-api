using System.Collections.Concurrent;
using Hydrotronics.TimersService.Data;
using Hydrotronics.TimersService.Options;
using Hydrotronics.TimersService.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Hydrotronics.TimersService.Hosting;

public static class TimersDatabase
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> InitLocks = new(StringComparer.Ordinal);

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
        var path = db.Database.GetDbConnection().DataSource;
        var gate = InitLocks.GetOrAdd(path, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureCreatedAsync(db, cancellationToken);
            await using var connection = db.Database.GetDbConnection();
            if (connection.State != System.Data.ConnectionState.Open)
            {
                await connection.OpenAsync(cancellationToken);
            }

            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;";
            await command.ExecuteNonQueryAsync(cancellationToken);
            await scope.ServiceProvider.GetRequiredService<SettingsService>().EnsureDefaultsAsync(cancellationToken);
            _ = scope.ServiceProvider.GetRequiredService<IOptions<TimersServiceOptions>>().Value;
        }
        finally
        {
            gate.Release();
        }
    }

    private static async Task EnsureCreatedAsync(TimersDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            await db.Database.EnsureCreatedAsync(cancellationToken);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 1 && ex.Message.Contains("already exists", StringComparison.OrdinalIgnoreCase))
        {
            // A concurrent host finished creating the same schema first.
        }
    }
}
