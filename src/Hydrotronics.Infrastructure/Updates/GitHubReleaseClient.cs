using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Hydrotronics.Infrastructure.Updates;

public sealed class GitHubReleaseClient(IHttpClientFactory httpFactory, IOptions<UpdatesOptions> options) : IGitHubReleaseClient
{
    public const string ClientName = "updates-github";

    public async Task<GitHubRelease?> GetLatestAsync(string repo, CancellationToken cancellationToken)
        => await GetReleaseAsync($"{options.Value.GitHubApiBase.TrimEnd('/')}/repos/{repo}/releases/latest", cancellationToken);

    public async Task<GitHubRelease?> GetByTagAsync(string repo, string tag, CancellationToken cancellationToken)
        => await GetReleaseAsync($"{options.Value.GitHubApiBase.TrimEnd('/')}/repos/{repo}/releases/tags/{Uri.EscapeDataString(tag)}", cancellationToken);

    public async Task DownloadAsync(string url, string destination, IProgress<int>? percent, CancellationToken cancellationToken)
    {
        var client = httpFactory.CreateClient(ClientName);
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temp = destination + ".part";
        await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
        await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var buffer = new byte[81920];
            long readTotal = 0;
            int read;
            var lastPercent = -1;
            while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                readTotal += read;
                if (total is > 0 && percent is not null)
                {
                    var value = (int)Math.Clamp(readTotal * 100 / total.Value, 0, 100);
                    if (value != lastPercent)
                    {
                        lastPercent = value;
                        percent.Report(value);
                    }
                }
            }
        }

        File.Move(temp, destination, overwrite: true);
        percent?.Report(100);
    }

    public async Task<string> GetStringAsync(string url, CancellationToken cancellationToken)
    {
        var client = httpFactory.CreateClient(ClientName);
        using var response = await client.GetAsync(url, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    public async Task<bool> CanReachAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.AllowGitHub)
        {
            return false;
        }

        try
        {
            var client = httpFactory.CreateClient(ClientName);
            using var response = await client.GetAsync(options.Value.GitHubApiBase.TrimEnd('/') + "/rate_limit", cancellationToken);
            return response.IsSuccessStatusCode || (int)response.StatusCode is 403 or 429;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    private async Task<GitHubRelease?> GetReleaseAsync(string url, CancellationToken cancellationToken)
    {
        if (!options.Value.AllowGitHub)
        {
            return null;
        }

        var client = httpFactory.CreateClient(ClientName);
        using var response = await client.GetAsync(url, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"GitHub returned {(int)response.StatusCode} for {url}.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        return Parse(document.RootElement);
    }

    internal static GitHubRelease Parse(JsonElement root)
    {
        var release = new GitHubRelease
        {
            Tag = root.TryGetProperty("tag_name", out var tag) ? tag.GetString() ?? "" : "",
            Name = root.TryGetProperty("name", out var name) ? name.GetString() : null,
            Body = root.TryGetProperty("body", out var body) ? body.GetString() : null,
            HtmlUrl = root.TryGetProperty("html_url", out var html) ? html.GetString() : null
        };
        if (root.TryGetProperty("published_at", out var published) && published.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(published.GetString(), out var publishedUtc))
        {
            release.PublishedUtc = publishedUtc.ToUniversalTime();
        }

        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                release.Assets.Add(new GitHubAsset
                {
                    Name = asset.TryGetProperty("name", out var assetName) ? assetName.GetString() ?? "" : "",
                    Size = asset.TryGetProperty("size", out var size) && size.TryGetInt64(out var bytes) ? bytes : 0,
                    DownloadUrl = asset.TryGetProperty("browser_download_url", out var download) ? download.GetString() ?? "" : ""
                });
            }
        }

        return release;
    }

    public static void Configure(HttpClient client)
    {
        client.Timeout = TimeSpan.FromMinutes(10);
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("hydrotronics-api", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }
}

public sealed class DisabledGitHubReleaseClient : IGitHubReleaseClient
{
    public Task<GitHubRelease?> GetLatestAsync(string repo, CancellationToken cancellationToken) => Task.FromResult<GitHubRelease?>(null);
    public Task<GitHubRelease?> GetByTagAsync(string repo, string tag, CancellationToken cancellationToken) => Task.FromResult<GitHubRelease?>(null);
    public Task DownloadAsync(string url, string destination, IProgress<int>? percent, CancellationToken cancellationToken)
        => Task.FromException(new HttpRequestException("GitHub downloads are disabled."));
    public Task<string> GetStringAsync(string url, CancellationToken cancellationToken)
        => Task.FromException<string>(new HttpRequestException("GitHub downloads are disabled."));
    public Task<bool> CanReachAsync(CancellationToken cancellationToken) => Task.FromResult(false);
}
