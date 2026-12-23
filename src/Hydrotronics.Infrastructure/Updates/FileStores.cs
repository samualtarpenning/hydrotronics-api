using System.Text.Json;
using Hydrotronics.Application.Updates;
using Microsoft.Extensions.Options;

namespace Hydrotronics.Infrastructure.Updates;

public sealed class UpdatePaths
{
    public UpdatePaths(IOptions<UpdatesOptions> options, string contentRoot)
    {
        var configured = options.Value.RootPath;
        Root = ResolveRoot(configured, contentRoot);
        Jobs = Path.Combine(Root, "jobs");
        Cache = Path.Combine(Root, "cache");
        SettingsFile = Path.Combine(Root, "settings.json");
        InventoryFile = Path.Combine(Root, "inventory.json");
        CacheIndexFile = Path.Combine(Cache, "cache-index.json");
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Jobs);
        Directory.CreateDirectory(Cache);
    }

    public string Root { get; }
    public string Jobs { get; }
    public string Cache { get; }
    public string SettingsFile { get; }
    public string InventoryFile { get; }
    public string CacheIndexFile { get; }

    public string JobFile(string jobId) => Path.Combine(Jobs, jobId + ".json");

    public string CacheDir(string target, string version)
    {
        var safeTarget = target.Replace(':', '_');
        var safeVersion = string.Join("_", version.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
        return Path.Combine(Cache, safeTarget, safeVersion);
    }

    private static string ResolveRoot(string configured, string contentRoot)
    {
        if (!string.IsNullOrWhiteSpace(configured) && Path.IsPathRooted(configured))
        {
            try
            {
                Directory.CreateDirectory(configured);
                return configured;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Fall through to a local data directory when the Pi path is not writable.
            }
        }

        var fallback = Path.Combine(contentRoot, "data", "updates");
        Directory.CreateDirectory(fallback);
        return fallback;
    }
}

public static class AtomicJson
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public static async Task WriteAsync<T>(string path, T value, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temp = path + ".tmp";
        await using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await JsonSerializer.SerializeAsync(stream, value, Json, cancellationToken);
            await stream.FlushAsync(cancellationToken);
        }

        File.Move(temp, path, overwrite: true);
    }

    public static async Task<T?> ReadAsync<T>(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return default;
        }

        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return await JsonSerializer.DeserializeAsync<T>(stream, Json, cancellationToken);
    }
}

public sealed class UpdateJobStore(UpdatePaths paths)
{
    public Task SaveAsync(UpdateJobDto job, CancellationToken cancellationToken)
        => AtomicJson.WriteAsync(paths.JobFile(job.JobId), job, cancellationToken);

    public Task<UpdateJobDto?> LoadAsync(string jobId, CancellationToken cancellationToken)
        => AtomicJson.ReadAsync<UpdateJobDto>(paths.JobFile(jobId), cancellationToken);

    public async Task<List<UpdateJobDto>> ListAsync(CancellationToken cancellationToken)
    {
        var jobs = new List<UpdateJobDto>();
        if (!Directory.Exists(paths.Jobs))
        {
            return jobs;
        }

        foreach (var file in Directory.GetFiles(paths.Jobs, "upd-*.json"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var job = await AtomicJson.ReadAsync<UpdateJobDto>(file, cancellationToken);
            if (job is not null)
            {
                jobs.Add(job);
            }
        }

        return jobs.OrderByDescending(item => item.CreatedUtc).ToList();
    }
}

public sealed class UpdateSettingsStore(UpdatePaths paths)
{
    public async Task<UpdateSettingsDto> LoadAsync(CancellationToken cancellationToken)
    {
        var stored = await AtomicJson.ReadAsync<UpdateSettingsDto>(paths.SettingsFile, cancellationToken);
        if (stored is null)
        {
            var defaults = UpdateSettingsValidator.Defaults();
            await SaveAsync(defaults, cancellationToken);
            return defaults;
        }

        try
        {
            return UpdateSettingsValidator.Validate(stored);
        }
        catch (UpdateProblemException)
        {
            return UpdateSettingsValidator.Defaults();
        }
    }

    public Task SaveAsync(UpdateSettingsDto settings, CancellationToken cancellationToken)
        => AtomicJson.WriteAsync(paths.SettingsFile, settings, cancellationToken);
}

public sealed class UpdateInventoryStore(UpdatePaths paths)
{
    public Task SaveAsync<T>(T value, CancellationToken cancellationToken)
        => AtomicJson.WriteAsync(paths.InventoryFile, value, cancellationToken);

    public Task<T?> LoadAsync<T>(CancellationToken cancellationToken)
        => AtomicJson.ReadAsync<T>(paths.InventoryFile, cancellationToken);
}
