using System.Text.Json;
using Hydrotronics.Application.Updates;
using Hydrotronics.Infrastructure.Updates;

namespace Hydrotronics.Tests;

public class KioskVersionTests
{
    private const string InstalledSha = "0685331d33356d71dc154100fa2588ffcc05873c0d111c4b9a8e52d6e0f36a42";
    private const string AvailableSha = "80617f4c53b56114d0037e003bb98507dfba4c35aaaaaaaaaaaaaaaaaaaaaaaa";

    [Fact]
    public void ParsesSemverAndShaProbeOutput()
    {
        var parsed = SshKioskClient.ParseProbeOutput("version=v1.0.0\nsha256=" + InstalledSha + "\n");
        Assert.Equal("v1.0.0", parsed.ReleaseVersion);
        Assert.Equal(InstalledSha, parsed.Sha256);
        Assert.Equal("v1.0.0", UpdateVersions.DisplayKioskVersion(parsed.ReleaseVersion, parsed.Sha256));
    }

    [Fact]
    public void ParsesLegacyShaOnlyProbeOutputWithoutExposingTheFullDigest()
    {
        var parsed = SshKioskClient.ParseProbeOutput(InstalledSha + "\n");
        Assert.Null(parsed.ReleaseVersion);
        Assert.Equal(InstalledSha, parsed.Sha256);
        var display = UpdateVersions.DisplayKioskVersion(parsed.ReleaseVersion, parsed.Sha256);
        Assert.Equal("0685331", display);
        Assert.NotEqual(InstalledSha, display);
        Assert.Equal(7, display!.Length);
    }

    [Fact]
    public void DisplayNeverReturnsAFullSha256()
    {
        Assert.Equal("0685331", UpdateVersions.DisplayKioskVersion(InstalledSha, InstalledSha));
        Assert.Equal("0685331", UpdateVersions.DisplayKioskVersion(null, InstalledSha));
        Assert.Null(UpdateVersions.DisplayKioskVersion(null, null));
    }

    [Fact]
    public void ResolvesSemverAvailableVersionFromTheReleaseTag()
    {
        Assert.Equal("v1.0.0", UpdateVersions.ResolveKioskAvailableVersion("v1.0.0", null, "80617f4c53b56114d0037e003bb98507dfba4c35"));
        Assert.Equal("v1.0.1", UpdateVersions.ResolveKioskAvailableVersion("latest", "v1.0.1", "80617f4"));
        Assert.Equal("80617f4", UpdateVersions.ResolveKioskAvailableVersion("latest", null, "80617f4c53b56114d0037e003bb98507dfba4c35"));
        Assert.False(UpdateVersions.IsSha256(UpdateVersions.ResolveKioskAvailableVersion(InstalledSha, InstalledSha, InstalledSha)));
    }

    [Fact]
    public void UpToDateWhenShaMatchesEvenIfDisplayVersionsDiffer()
    {
        Assert.True(UpdateVersions.KioskIsUpToDate(InstalledSha, InstalledSha.ToUpperInvariant(), "0685331", "v1.0.0"));
        Assert.False(UpdateVersions.KioskIsUpToDate(InstalledSha, AvailableSha, "0685331", "v1.0.0"));
    }

    [Fact]
    public void UpToDateWhenSemverCurrentIsAtLeastAvailable()
    {
        Assert.True(UpdateVersions.KioskIsUpToDate(InstalledSha, AvailableSha, "v1.0.0", "v1.0.0"));
        Assert.True(UpdateVersions.KioskIsUpToDate(InstalledSha, AvailableSha, "v1.0.1", "v1.0.0"));
        Assert.False(UpdateVersions.KioskIsUpToDate(InstalledSha, AvailableSha, "v1.0.0", "v1.0.1"));
    }

    [Fact]
    public void ParsesASemverKioskReleaseFromGitHubJson()
    {
        using var document = JsonDocument.Parse(
            """
            {
              "tag_name": "v1.0.0",
              "name": "v1.0.0",
              "body": "Kiosk v1.0.0",
              "html_url": "https://github.com/samualtarpenning/hydrotronics-kiosk/releases/tag/v1.0.0",
              "published_at": "2026-12-23T03:00:00Z",
              "assets": [
                {
                  "name": "hydroponics-ui-linux-arm64.tar.gz",
                  "size": 2048,
                  "browser_download_url": "https://example.test/hydroponics-ui-linux-arm64.tar.gz"
                },
                {
                  "name": "release-info.json",
                  "size": 128,
                  "browser_download_url": "https://example.test/release-info.json"
                }
              ]
            }
            """);

        var release = GitHubReleaseClient.Parse(document.RootElement);
        Assert.Equal("v1.0.0", release.Tag);
        Assert.Equal("v1.0.0", UpdateVersions.ResolveKioskAvailableVersion(release.Tag, "v1.0.0", "80617f4"));
        Assert.Contains(release.Assets, asset => asset.Name == "release-info.json");
        Assert.Contains(release.Assets, asset => asset.Name == "hydroponics-ui-linux-arm64.tar.gz");
    }

    [Fact]
    public async Task FetchPrefersLatestSemverReleaseAndFallsBackToLegacyLatestTag()
    {
        var github = new RecordingGitHubClient
        {
            Latest = SemverRelease(),
            Legacy = LegacyRelease()
        };

        var preferred = await UpdateCoordinator.FetchKioskReleaseAsync(github, "samualtarpenning/hydrotronics-kiosk", CancellationToken.None);
        Assert.Equal("v1.0.0", preferred!.Tag);
        Assert.Equal(["latest-endpoint"], github.Calls);

        github.Calls.Clear();
        github.Latest = null;
        var fallback = await UpdateCoordinator.FetchKioskReleaseAsync(github, "samualtarpenning/hydrotronics-kiosk", CancellationToken.None);
        Assert.Equal("latest", fallback!.Tag);
        Assert.Equal(["latest-endpoint", "tag:latest"], github.Calls);
    }

    private static GitHubRelease SemverRelease() => new()
    {
        Tag = "v1.0.0",
        Assets =
        {
            new GitHubAsset { Name = "hydroponics-ui-linux-arm64.tar.gz", DownloadUrl = "https://example.test/kiosk.tgz" },
            new GitHubAsset { Name = "release-info.json", DownloadUrl = "https://example.test/release-info.json" }
        }
    };

    private static GitHubRelease LegacyRelease() => new()
    {
        Tag = "latest",
        Assets =
        {
            new GitHubAsset { Name = "hydroponics-ui-linux-arm64.tar.gz", DownloadUrl = "https://example.test/legacy.tgz" }
        }
    };

    private sealed class RecordingGitHubClient : IGitHubReleaseClient
    {
        public GitHubRelease? Latest { get; set; }
        public GitHubRelease? Legacy { get; set; }
        public List<string> Calls { get; } = [];

        public Task<GitHubRelease?> GetLatestAsync(string repo, CancellationToken cancellationToken)
        {
            Calls.Add("latest-endpoint");
            return Task.FromResult(Latest);
        }

        public Task<GitHubRelease?> GetByTagAsync(string repo, string tag, CancellationToken cancellationToken)
        {
            Calls.Add("tag:" + tag);
            return Task.FromResult(Legacy);
        }

        public Task DownloadAsync(string url, string destination, IProgress<int>? percent, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task<string> GetStringAsync(string url, CancellationToken cancellationToken)
            => Task.FromResult("");

        public Task<bool> CanReachAsync(CancellationToken cancellationToken) => Task.FromResult(true);
    }
}
