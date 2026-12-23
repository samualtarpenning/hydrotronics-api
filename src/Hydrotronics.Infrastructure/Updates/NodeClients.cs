using System.Diagnostics;
using System.Security.Cryptography;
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

public sealed class SshKioskClient(IOptions<UpdatesOptions> options, ILogger<SshKioskClient> logger) : IKioskClient
{
    public async Task<KioskStatus> ProbeAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.ProbeLan)
        {
            return new KioskStatus { Online = false };
        }

        var sha = await RunSshAsync("cat /opt/hydroponics/.installed-sha256", cancellationToken);
        if (sha.ExitCode != 0)
        {
            return new KioskStatus { Online = false };
        }

        var commit = await RunSshAsync("python3 -c \"import json;print(json.load(open('/opt/hydroponics/.release-info.json')).get('commit',''))\"", cancellationToken);
        return new KioskStatus
        {
            Online = true,
            InstalledSha256 = sha.Output.Trim().ToLowerInvariant(),
            Commit = string.IsNullOrWhiteSpace(commit.Output) ? null : commit.Output.Trim()
        };
    }

    public async Task PushAndInstallAsync(string localFile, string sha256, IProgress<int>? percent, CancellationToken cancellationToken)
    {
        var fileName = Path.GetFileName(localFile);
        var remote = "/home/samual/incoming/" + fileName;
        percent?.Report(10);
        var copy = await RunScpAsync(localFile, remote, cancellationToken);
        if (copy.ExitCode != 0)
        {
            throw new InvalidOperationException("scp to the kiosk failed: " + copy.Output);
        }

        percent?.Report(60);
        var remoteHash = await RunSshAsync("sha256sum " + remote, cancellationToken);
        if (remoteHash.ExitCode != 0 || !remoteHash.Output.StartsWith(sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("kiosk SHA-256 did not match the cached artifact.");
        }

        percent?.Report(80);
        // The kiosk updater on the AP cannot reach GitHub. Phase 1 requires:
        //   hydroponics-ui-update --source <file> --sha256 <hex>
        var install = await RunSshAsync($"hydroponics-ui-update --source {remote} --sha256 {sha256}", cancellationToken);
        if (install.ExitCode != 0)
        {
            throw new InvalidOperationException("kiosk updater failed: " + install.Output);
        }

        percent?.Report(100);
    }

    private Task<ProcessResult> RunSshAsync(string remoteCommand, CancellationToken cancellationToken)
    {
        var opt = options.Value;
        var args = SshBase(opt) + " " + opt.KioskUser + "@" + opt.KioskHost + " " + Quote(remoteCommand);
        return RunAsync("ssh", args, cancellationToken);
    }

    private Task<ProcessResult> RunScpAsync(string localFile, string remotePath, CancellationToken cancellationToken)
    {
        var opt = options.Value;
        var args = "-i " + Quote(opt.KioskSshKeyPath)
            + " -o StrictHostKeyChecking=yes -o UserKnownHostsFile=" + Quote(opt.KioskKnownHostsPath)
            + " -o BatchMode=yes "
            + Quote(localFile) + " " + opt.KioskUser + "@" + opt.KioskHost + ":" + remotePath;
        return RunAsync("scp", args, cancellationToken);
    }

    private static string SshBase(UpdatesOptions opt)
        => "-i " + Quote(opt.KioskSshKeyPath)
            + " -o StrictHostKeyChecking=yes -o UserKnownHostsFile=" + Quote(opt.KioskKnownHostsPath)
            + " -o BatchMode=yes -o ConnectTimeout=5";

    private async Task<ProcessResult> RunAsync(string file, string args, CancellationToken cancellationToken)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = file,
                    Arguments = args,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false
                }
            };
            process.Start();
            var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            var output = (await stdout) + (await stderr);
            return new ProcessResult(process.ExitCode, output);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            logger.LogWarning(ex, "Kiosk {File} failed to start.", file);
            return new ProcessResult(1, ex.Message);
        }
    }

    private static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    private readonly record struct ProcessResult(int ExitCode, string Output);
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
        var started = await RunAsync("systemctl", "start --no-block " + unit, cancellationToken);
        if (started != 0)
        {
            started = await RunAsync("sudo", "-n /usr/bin/systemctl start --no-block " + unit, cancellationToken);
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
        var args = "--tag " + tag + (force ? " --force" : "");
        var code = await RunAsync(script, args, cancellationToken);
        if (code != 0)
        {
            code = await RunAsync("sudo", "-n " + script + " " + args, cancellationToken);
        }

        if (code != 0)
        {
            throw new InvalidOperationException("hydrotronics-timers-update exited " + code + ".");
        }
    }

    private async Task<int> RunAsync(string file, string args, CancellationToken cancellationToken)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = file,
                    Arguments = args,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false
                }
            };
            process.Start();
            await process.WaitForExitAsync(cancellationToken);
            return process.ExitCode;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            logger.LogWarning(ex, "Helper command {File} failed to start.", file);
            return 1;
        }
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
