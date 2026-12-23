using System.Diagnostics;
using System.Security.Cryptography;
using Hydrotronics.Application.Updates;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hydrotronics.Infrastructure.Updates;

public sealed class HttpLanProbe(IHttpClientFactory httpFactory) : ILanProbe
{
    public const string ClientName = "updates-lan";

    public async Task<bool> HttpOkAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            var client = httpFactory.CreateClient(ClientName);
            using var response = await client.GetAsync(url, cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }
}

public sealed class SshKioskClient : IKioskClient
{
    internal const int ConnectTimeoutSeconds = 10;
    internal const string VersionCommand = "version";
    internal const string InstalledShaCommand = "cat /opt/hydroponics/.installed-sha256";
    internal const string ReleaseCommitCommand =
        "python3 -c \"import json;print(json.load(open('/opt/hydroponics/.release-info.json')).get('commit',''))\"";

    private readonly IOptions<UpdatesOptions> _options;
    private readonly ILogger<SshKioskClient> _logger;
    private readonly IKioskProcessRunner _runner;

    public SshKioskClient(IOptions<UpdatesOptions> options, ILogger<SshKioskClient> logger)
        : this(options, logger, new KioskProcessRunner(logger))
    {
    }

    internal SshKioskClient(IOptions<UpdatesOptions> options, ILogger<SshKioskClient> logger, IKioskProcessRunner runner)
    {
        _options = options;
        _logger = logger;
        _runner = runner;
    }

    public async Task<KioskStatus> ProbeAsync(CancellationToken cancellationToken)
    {
        if (!_options.Value.ProbeLan)
        {
            return new KioskStatus { Online = false };
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProbeBudget(_options.Value));
        try
        {
            var probe = await RunSshAsync(VersionCommand, timeout.Token);
            if (probe.ExitCode != 0 && ShouldFallbackToLegacyProbe(probe))
            {
                probe = await RunSshAsync(InstalledShaCommand, timeout.Token);
            }

            if (probe.ExitCode != 0)
            {
                _logger.LogWarning(
                    "Kiosk SSH probe failed with exit {ExitCode}: {Error}",
                    probe.ExitCode,
                    ProbeError(probe));
                return new KioskStatus { Online = false };
            }

            var parsed = ParseProbeOutput(probe.StandardOutput);
            return new KioskStatus
            {
                Online = true,
                InstalledSha256 = parsed.Sha256,
                ReleaseVersion = parsed.ReleaseVersion
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Kiosk SSH probe timed out after {TimeoutSeconds}s.", ProbeBudget(_options.Value).TotalSeconds);
            return new KioskStatus { Online = false };
        }
    }

    public async Task PushAndInstallAsync(string localFile, string sha256, IProgress<int>? percent, CancellationToken cancellationToken)
    {
        var fileName = Path.GetFileName(localFile);
        var remote = "/home/samual/incoming/" + fileName;
        percent?.Report(10);
        var copy = await RunScpAsync(localFile, remote, cancellationToken);
        if (copy.ExitCode != 0)
        {
            throw new InvalidOperationException("scp to the kiosk failed: " + CombinedOutput(copy));
        }

        percent?.Report(60);
        var remoteHash = await RunSshAsync("sha256sum " + remote, cancellationToken);
        if (remoteHash.ExitCode != 0 || !remoteHash.StandardOutput.StartsWith(sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("kiosk SHA-256 did not match the cached artifact.");
        }

        percent?.Report(80);
        // The kiosk updater on the AP cannot reach GitHub. Phase 1 requires:
        //   hydroponics-ui-update --source <file> --sha256 <hex>
        // Do not pass extra flags such as --version: the kiosk tarball already
        // contains .release-version, and the installed updater extracts it.
        var install = await RunSshAsync($"hydroponics-ui-update --source {remote} --sha256 {sha256}", cancellationToken);
        if (install.ExitCode != 0)
        {
            throw new InvalidOperationException("kiosk updater failed: " + CombinedOutput(install));
        }

        percent?.Report(100);
    }

    internal static IReadOnlyList<string> BuildSshArguments(UpdatesOptions opt, string remoteCommand)
        =>
        [
            "-i", opt.KioskSshKeyPath,
            "-o", "StrictHostKeyChecking=yes",
            "-o", "UserKnownHostsFile=" + opt.KioskKnownHostsPath,
            "-o", "BatchMode=yes",
            "-o", "ConnectTimeout=" + ConnectTimeoutSeconds,
            opt.KioskUser + "@" + opt.KioskHost,
            remoteCommand
        ];

    internal static IReadOnlyList<string> BuildScpArguments(UpdatesOptions opt, string localFile, string remotePath)
        =>
        [
            "-O",
            "-i", opt.KioskSshKeyPath,
            "-o", "StrictHostKeyChecking=yes",
            "-o", "UserKnownHostsFile=" + opt.KioskKnownHostsPath,
            "-o", "BatchMode=yes",
            "-o", "ConnectTimeout=" + ConnectTimeoutSeconds,
            localFile,
            opt.KioskUser + "@" + opt.KioskHost + ":" + remotePath
        ];

    internal static TimeSpan ProbeBudget(UpdatesOptions options)
    {
        var checkSeconds = Math.Clamp(options.CheckTimeoutSeconds, 1, 60);
        var minimum = ConnectTimeoutSeconds * 2 + 5;
        return TimeSpan.FromSeconds(Math.Max(checkSeconds, minimum));
    }

    private Task<KioskProcessResult> RunSshAsync(string remoteCommand, CancellationToken cancellationToken)
        => _runner.RunAsync("ssh", BuildSshArguments(_options.Value, remoteCommand), cancellationToken);

    private Task<KioskProcessResult> RunScpAsync(string localFile, string remotePath, CancellationToken cancellationToken)
        => _runner.RunAsync("scp", BuildScpArguments(_options.Value, localFile, remotePath), cancellationToken);

    private static string CombinedOutput(KioskProcessResult result)
        => result.StandardOutput + result.StandardError;

    private static string ProbeError(KioskProcessResult result)
    {
        var error = string.IsNullOrWhiteSpace(result.StandardError) ? result.StandardOutput : result.StandardError;
        return string.IsNullOrWhiteSpace(error) ? "(no output)" : error.Trim();
    }

    internal static bool ShouldFallbackToLegacyProbe(KioskProcessResult result)
        => result.ExitCode is not 0 and not 255;

    internal static KioskProbeReading ParseProbeOutput(string? output)
    {
        string? version = null;
        string? sha = null;
        if (string.IsNullOrWhiteSpace(output))
        {
            return new KioskProbeReading(null, null);
        }

        foreach (var raw in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = raw.IndexOf('=');
            if (separator > 0)
            {
                var key = raw[..separator].Trim();
                var value = raw[(separator + 1)..].Trim();
                if (key.Equals("version", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(value))
                {
                    version = value;
                }
                else if ((key.Equals("sha256", StringComparison.OrdinalIgnoreCase) || key.Equals("sha", StringComparison.OrdinalIgnoreCase))
                    && UpdateVersions.IsSha256(value))
                {
                    sha = value.ToLowerInvariant();
                }

                continue;
            }

            if (UpdateVersions.IsSha256(raw))
            {
                sha ??= raw.ToLowerInvariant();
            }
            else if (UpdateVersions.IsSemver(raw))
            {
                version ??= raw;
            }
        }

        return new KioskProbeReading(version, sha);
    }
}

internal readonly record struct KioskProbeReading(string? ReleaseVersion, string? Sha256);

internal interface IKioskProcessRunner
{
    Task<KioskProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken);
}

internal readonly record struct KioskProcessResult(int ExitCode, string StandardOutput, string StandardError);

internal sealed class KioskProcessRunner(ILogger? logger = null) : IKioskProcessRunner
{
    public static KioskProcessRunner Instance { get; } = new();

    public async Task<KioskProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        try
        {
            using var process = new Process { StartInfo = ProcessArguments.Create(fileName, arguments, redirect: true) };
            process.Start();
            var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
            try
            {
                await process.WaitForExitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                TryKill(process);
                throw;
            }

            return new KioskProcessResult(process.ExitCode, await stdout, await stderr);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            logger?.LogWarning(ex, "Kiosk {File} failed to start.", fileName);
            return new KioskProcessResult(1, "", ex.Message);
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }
}

public sealed class SystemdUpdateHelper(IOptions<UpdatesOptions> options, ILogger<SystemdUpdateHelper> logger) : IUpdateHelper
{
    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken)
    {
        if (string.Equals(options.Value.HelperMode, "simulate", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(true);
        }

        var unit = "/etc/systemd/system/hydrotronics-updater@.service";
        var script = "/usr/local/lib/hydrotronics/hydrotronics-updater-job";
        return Task.FromResult(File.Exists(unit) && File.Exists(script));
    }

    public async Task StartServerUpdateAsync(string jobId, CancellationToken cancellationToken)
    {
        if (string.Equals(options.Value.HelperMode, "simulate", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var unit = options.Value.HelperUnitPrefix + jobId + ".service";
        var started = await RunAsync("systemctl", ["start", "--no-block", unit], cancellationToken);
        if (started != 0)
        {
            started = await RunAsync("sudo", ["-n", "/usr/bin/systemctl", "start", "--no-block", unit], cancellationToken);
        }

        if (started != 0)
        {
            throw new InvalidOperationException("Could not start " + unit + ".");
        }
    }

    public async Task InstallTimersAsync(string tag, bool force, CancellationToken cancellationToken)
    {
        if (string.Equals(options.Value.HelperMode, "simulate", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var script = options.Value.TimersUpdateScript;
        var args = force ? new[] { "--tag", tag, "--force" } : ["--tag", tag];
        var code = await RunAsync(script, args, cancellationToken);
        if (code != 0)
        {
            var sudoArgs = new string[args.Length + 2];
            sudoArgs[0] = "-n";
            sudoArgs[1] = script;
            args.CopyTo(sudoArgs, 2);
            code = await RunAsync("sudo", sudoArgs, cancellationToken);
        }

        if (code != 0)
        {
            throw new InvalidOperationException("hydrotronics-timers-update exited " + code + ".");
        }
    }

    internal static IReadOnlyList<string> BuildSystemctlStartArguments(string unit)
        => ["start", "--no-block", unit];

    internal static IReadOnlyList<string> BuildTimersUpdateArguments(string tag, bool force)
        => force ? ["--tag", tag, "--force"] : ["--tag", tag];

    private async Task<int> RunAsync(string file, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        try
        {
            using var process = new Process { StartInfo = ProcessArguments.Create(file, arguments, redirect: true) };
            process.Start();
            var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
            try
            {
                await process.WaitForExitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }

                throw;
            }

            _ = await stdout;
            _ = await stderr;
            return process.ExitCode;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            logger.LogWarning(ex, "Helper command {File} failed to start.", file);
            return 1;
        }
    }
}

internal static class ProcessArguments
{
    public static ProcessStartInfo Create(string fileName, IReadOnlyList<string> arguments, bool redirect)
    {
        var start = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardOutput = redirect,
            RedirectStandardError = redirect,
            UseShellExecute = false
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }
}

public static class Hashing
{
    public static async Task<string> Sha256FileAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static string? ReadSha256File(string text)
    {
        var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        if (line is null)
        {
            return null;
        }

        var token = line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0].Trim().ToLowerInvariant();
        return token.Length == 64 ? token : null;
    }
}
