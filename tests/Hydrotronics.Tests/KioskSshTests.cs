using System.Diagnostics;
using Hydrotronics.Infrastructure.Updates;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hydrotronics.Tests;

public class KioskSshArgumentTests
{
    [Fact]
    public void SshAndScpArgumentsPassPathsVerbatimWithoutSingleQuotes()
    {
        var options = SampleOptions();
        var ssh = SshKioskClient.BuildSshArguments(options, SshKioskClient.VersionCommand);
        var scp = SshKioskClient.BuildScpArguments(
            options,
            "/var/lib/hydrotronics/updates/cache/hydroponics-ui-linux-arm64.tar.gz",
            "/home/samual/incoming/hydroponics-ui-linux-arm64.tar.gz");

        Assert.DoesNotContain(ssh, argument => argument.StartsWith('\'') || argument.EndsWith('\''));
        Assert.DoesNotContain(scp, argument => argument.StartsWith('\'') || argument.EndsWith('\''));
        Assert.Contains(options.KioskSshKeyPath, ssh);
        Assert.DoesNotContain("'" + options.KioskSshKeyPath + "'", ssh);
        Assert.Contains("UserKnownHostsFile=" + options.KioskKnownHostsPath, ssh);
        Assert.Contains("ConnectTimeout=10", ssh);
        Assert.Equal(SshKioskClient.VersionCommand, ssh[^1]);
        Assert.Equal("-O", scp[0]);
        Assert.Contains(options.KioskSshKeyPath, scp);
        Assert.Contains("ConnectTimeout=10", scp);
        Assert.Equal("/var/lib/hydrotronics/updates/cache/hydroponics-ui-linux-arm64.tar.gz", scp[^2]);
        Assert.Equal("samual@10.42.0.10:/home/samual/incoming/hydroponics-ui-linux-arm64.tar.gz", scp[^1]);
    }

    [Fact]
    public void HelperArgumentsStayUnquoted()
    {
        Assert.Equal(["start", "--no-block", "hydrotronics-updater@upd-1.service"], SystemdUpdateHelper.BuildSystemctlStartArguments("hydrotronics-updater@upd-1.service"));
        Assert.Equal(["--tag", "v1.2.3", "--force"], SystemdUpdateHelper.BuildTimersUpdateArguments("v1.2.3", force: true));
        Assert.DoesNotContain(SystemdUpdateHelper.BuildTimersUpdateArguments("v1.2.3", force: false), argument => argument.Contains('\''));
    }

    [Fact]
    public void ProbeBudgetAllowsTwoTenSecondConnects()
    {
        var budget = SshKioskClient.ProbeBudget(new UpdatesOptions { CheckTimeoutSeconds = 10 });
        Assert.True(budget >= TimeSpan.FromSeconds(25));
        Assert.True(SshKioskClient.ProbeBudget(new UpdatesOptions()) >= TimeSpan.FromSeconds(SshKioskClient.ConnectTimeoutSeconds));
    }

    private static UpdatesOptions SampleOptions() => new()
    {
        KioskHost = "10.42.0.10",
        KioskUser = "samual",
        KioskSshKeyPath = "/var/lib/hydrotronics/.ssh/kiosk_ed25519",
        KioskKnownHostsPath = "/var/lib/hydrotronics/.ssh/known_hosts"
    };
}

public class KioskSshProbeTests
{
    [Fact]
    public async Task MissingInstalledShaStillReportsTheKioskOnline()
    {
        var runner = new ScriptedRunner
        {
            Handler = (_, arguments) =>
            {
                var command = arguments[^1];
                if (command == SshKioskClient.VersionCommand)
                {
                    return new KioskProcessResult(0, "version=\nsha256=\n", "");
                }

                return new KioskProcessResult(0, "", "");
            }
        };
        var client = CreateClient(runner);

        var status = await client.ProbeAsync(CancellationToken.None);

        Assert.True(status.Online);
        Assert.Null(status.InstalledSha256);
        Assert.Null(status.ReleaseVersion);
        Assert.Null(status.Commit);
        Assert.All(runner.Calls, call =>
        {
            Assert.Contains("/var/lib/hydrotronics/.ssh/kiosk_ed25519", call.Arguments);
            Assert.DoesNotContain(call.Arguments, argument => argument.StartsWith('\'') || argument.EndsWith('\''));
        });
        Assert.Contains(runner.Calls, call => call.FileName == "ssh" && call.Arguments.Contains("ConnectTimeout=10"));
    }

    [Fact]
    public async Task InstalledShaIsReturnedWhenTheMarkerExists()
    {
        const string sha = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        var runner = new ScriptedRunner
        {
            Handler = (_, arguments) => arguments[^1] == SshKioskClient.VersionCommand
                ? new KioskProcessResult(0, "version=\nsha256=" + sha + "\n", "")
                : new KioskProcessResult(1, "", "rejected command")
        };

        var status = await CreateClient(runner).ProbeAsync(CancellationToken.None);

        Assert.True(status.Online);
        Assert.Equal(sha, status.InstalledSha256);
        Assert.Null(status.ReleaseVersion);
        Assert.Equal("aaaaaaa", Hydrotronics.Application.Updates.UpdateVersions.DisplayKioskVersion(status.ReleaseVersion, status.InstalledSha256));
    }

    [Fact]
    public async Task SemverProbeOutputKeepsTheFullShaAndReleaseVersion()
    {
        const string sha = "0685331d33356d71dc154100fa2588ffcc05873c0d111c4b9a8e52d6e0f36a42";
        var runner = new ScriptedRunner
        {
            Handler = (_, arguments) => arguments[^1] == SshKioskClient.VersionCommand
                ? new KioskProcessResult(0, "version=v1.0.0\nsha256=" + sha + "\n", "")
                : new KioskProcessResult(1, "", "rejected command")
        };

        var status = await CreateClient(runner).ProbeAsync(CancellationToken.None);

        Assert.True(status.Online);
        Assert.Equal("v1.0.0", status.ReleaseVersion);
        Assert.Equal(sha, status.InstalledSha256);
        Assert.Equal("v1.0.0", Hydrotronics.Application.Updates.UpdateVersions.DisplayKioskVersion(status.ReleaseVersion, status.InstalledSha256));
        Assert.Single(runner.Calls);
    }

    [Fact]
    public async Task LegacyShaOnlyProbeFallsBackAndKeepsTheFullHash()
    {
        const string sha = "0685331d33356d71dc154100fa2588ffcc05873c0d111c4b9a8e52d6e0f36a42";
        var runner = new ScriptedRunner
        {
            Handler = (_, arguments) => arguments[^1] == SshKioskClient.VersionCommand
                ? new KioskProcessResult(1, "", "rejected command")
                : new KioskProcessResult(0, sha + "\n", "")
        };

        var status = await CreateClient(runner).ProbeAsync(CancellationToken.None);

        Assert.True(status.Online);
        Assert.Null(status.ReleaseVersion);
        Assert.Equal(sha, status.InstalledSha256);
        Assert.Equal("0685331", Hydrotronics.Application.Updates.UpdateVersions.DisplayKioskVersion(status.ReleaseVersion, status.InstalledSha256));
        Assert.Equal(2, runner.Calls.Count);
        Assert.Equal(SshKioskClient.InstalledShaCommand, runner.Calls[1].Arguments[^1]);
    }

    [Fact]
    public async Task SshFailureMarksTheKioskOffline()
    {
        var runner = new ScriptedRunner
        {
            Handler = (_, _) => new KioskProcessResult(255, "", "ssh: connect to host 10.42.0.10 port 22: Connection timed out")
        };

        var status = await CreateClient(runner).ProbeAsync(CancellationToken.None);

        Assert.False(status.Online);
        Assert.Null(status.InstalledSha256);
        Assert.Single(runner.Calls);
    }

    [Fact]
    public async Task PushUsesLegacyScpAndUnquotedArguments()
    {
        var runner = new ScriptedRunner
        {
            Handler = (file, arguments) =>
            {
                if (file == "scp")
                {
                    return new KioskProcessResult(0, "", "");
                }

                var command = arguments[^1];
                if (command.StartsWith("sha256sum ", StringComparison.Ordinal))
                {
                    return new KioskProcessResult(0, "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb  file\n", "");
                }

                return new KioskProcessResult(0, "", "");
            }
        };

        await CreateClient(runner).PushAndInstallAsync(
            "/tmp/hydroponics-ui-linux-arm64.tar.gz",
            "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            percent: null,
            CancellationToken.None);

        var scp = Assert.Single(runner.Calls, call => call.FileName == "scp");
        Assert.Equal("-O", scp.Arguments[0]);
        Assert.DoesNotContain(scp.Arguments, argument => argument.StartsWith('\'') || argument.EndsWith('\''));
        Assert.Contains("/var/lib/hydrotronics/.ssh/kiosk_ed25519", scp.Arguments);
        Assert.Contains("ConnectTimeout=10", scp.Arguments);
        var install = Assert.Single(runner.Calls, call => call.FileName == "ssh" && call.Arguments[^1].StartsWith("hydroponics-ui-update ", StringComparison.Ordinal));
        Assert.Equal(
            "hydroponics-ui-update --source /home/samual/incoming/hydroponics-ui-linux-arm64.tar.gz --sha256 bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            install.Arguments[^1]);
        Assert.DoesNotContain("--version", install.Arguments[^1], StringComparison.Ordinal);
    }

    private static SshKioskClient CreateClient(ScriptedRunner runner)
        => new(
            Options.Create(new UpdatesOptions { ProbeLan = true }),
            NullLogger<SshKioskClient>.Instance,
            runner);

    private sealed class ScriptedRunner : IKioskProcessRunner
    {
        public List<(string FileName, IReadOnlyList<string> Arguments)> Calls { get; } = [];
        public required Func<string, IReadOnlyList<string>, KioskProcessResult> Handler { get; init; }

        public Task<KioskProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            Calls.Add((fileName, arguments.ToArray()));
            return Task.FromResult(Handler(fileName, arguments));
        }
    }
}

public class KioskSshCommandScriptTests
{
    [Fact]
    public void MissingInstalledShaExitsZeroWithEmptyOutput()
    {
        using var env = new ScriptEnv();
        var result = env.Run("cat /opt/hydroponics/.installed-sha256");
        Assert.Equal(0, result.Code);
        Assert.Equal("", result.Stdout.Trim());
    }

    [Fact]
    public void VersionCommandPrintsSemverAndShaWhenBothMarkersExist()
    {
        using var env = new ScriptEnv();
        const string sha = "0685331d33356d71dc154100fa2588ffcc05873c0d111c4b9a8e52d6e0f36a42";
        File.WriteAllText(env.ShaFile, sha + "\n");
        File.WriteAllText(env.VersionFile, "v1.0.0\n");

        var result = env.Run("version");

        Assert.Equal(0, result.Code);
        Assert.Equal("version=v1.0.0\nsha256=" + sha, result.Stdout.Trim());
    }

    [Fact]
    public void VersionCommandPrintsShaWhenReleaseVersionIsMissing()
    {
        using var env = new ScriptEnv();
        const string sha = "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";
        File.WriteAllText(env.ShaFile, sha + "\n");

        var result = env.Run("version");

        Assert.Equal(0, result.Code);
        Assert.Equal("version=\nsha256=" + sha, result.Stdout.Trim());
    }

    [Fact]
    public void PresentInstalledShaIsPrinted()
    {
        using var env = new ScriptEnv();
        const string sha = "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";
        File.WriteAllText(env.ShaFile, sha + "\n");

        var result = env.Run("cat /opt/hydroponics/.installed-sha256");

        Assert.Equal(0, result.Code);
        Assert.Equal(sha, result.Stdout.Trim());
    }

    [Theory]
    [InlineData("scp -t /home/samual/incoming/hydroponics-ui-linux-arm64.tar.gz")]
    [InlineData("scp -t /home/samual/incoming")]
    [InlineData("scp -p -t /home/samual/incoming/hydroponics-ui-linux-arm64.tar.gz")]
    public void LegacyScpUploadPathsAreAccepted(string command)
    {
        using var env = new ScriptEnv();
        var result = env.Run(command);
        Assert.True(result.Code == 0, result.Stderr);
        var logged = File.ReadAllText(env.ScpLog);
        Assert.Contains("-t", logged, StringComparison.Ordinal);
        Assert.Contains("/home/samual/incoming", logged, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("scp -t /home/samual/incoming/../.ssh/authorized_keys")]
    [InlineData("scp -t /tmp/evil.tar.gz")]
    [InlineData("scp -f /home/samual/incoming/hydroponics-ui-linux-arm64.tar.gz")]
    [InlineData("internal-sftp")]
    [InlineData("/usr/lib/openssh/sftp-server")]
    [InlineData("rm -rf /")]
    [InlineData("cat /etc/passwd")]
    public void TraversalAndUnknownCommandsAreRejected(string command)
    {
        using var env = new ScriptEnv();
        var result = env.Run(command);
        Assert.NotEqual(0, result.Code);
        Assert.Contains("rejected", result.Stderr, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(env.ScpLog));
    }

    private sealed class ScriptEnv : IDisposable
    {
        public string Directory { get; } = Path.Combine(Path.GetTempPath(), $"hydro-kiosk-ssh-{Guid.NewGuid():N}");
        public string ShaFile => Path.Combine(Directory, ".installed-sha256");
        public string VersionFile => Path.Combine(Directory, ".release-version");
        public string ScpLog => Path.Combine(Directory, "scp.log");
        private string Bin => Path.Combine(Directory, "bin");

        public ScriptEnv()
        {
            System.IO.Directory.CreateDirectory(Bin);
            var scp = Path.Combine(Bin, "scp");
            File.WriteAllText(scp, """
                #!/bin/bash
                printf '%s\n' "$*" >> "$HYDRO_KIOSK_SCP_LOG"
                exit 0
                """);
            using var chmod = Process.Start(new ProcessStartInfo
            {
                FileName = "chmod",
                ArgumentList = { "755", scp },
                UseShellExecute = false
            }) ?? throw new InvalidOperationException("Could not chmod the fake scp command.");
            chmod.WaitForExit();
        }

        public (int Code, string Stdout, string Stderr) Run(string command)
        {
            var start = new ProcessStartInfo
            {
                FileName = "bash",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            start.ArgumentList.Add(Path.Combine(RepoRoot(), "deploy/kiosk-ssh-command.sh"));
            start.Environment["SSH_ORIGINAL_COMMAND"] = command;
            start.Environment["HYDRO_KIOSK_SHA_FILE"] = ShaFile;
            start.Environment["HYDRO_KIOSK_VERSION_FILE"] = VersionFile;
            start.Environment["HYDRO_KIOSK_SCP_LOG"] = ScpLog;
            start.Environment["PATH"] = Bin + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");

            using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start kiosk-ssh-command.sh.");
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();
            return (process.ExitCode, stdout, stderr);
        }

        public void Dispose()
        {
            if (System.IO.Directory.Exists(Directory))
            {
                System.IO.Directory.Delete(Directory, recursive: true);
            }
        }

        private static string RepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "deploy", "kiosk-ssh-command.sh")))
                {
                    return dir.FullName;
                }

                dir = dir.Parent;
            }

            throw new InvalidOperationException("Could not find the repository root.");
        }
    }
}
