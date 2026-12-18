using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;

namespace Hydrotronics.Infrastructure.Hosting;

public interface IOsClock
{
    Task<OsClockStatus?> TryStatusAsync(CancellationToken cancellationToken);
    Task<bool> TryEnableNtpAsync(CancellationToken cancellationToken);
    Task<bool> TrySetUtcAsync(DateTimeOffset utc, CancellationToken cancellationToken);
    Task<bool> TryEnsureSyncAsync(CancellationToken cancellationToken);
}

public sealed record OsClockStatus(bool NtpEnabled, bool NtpSynchronized, DateTimeOffset Utc);

/// <summary>
/// Talks to the root helper at <c>/usr/local/bin/hydrotronics-time</c> through <c>sudo -n</c>.
/// When the helper is missing, or sudo will not run it, every call fails soft so the API can use the stored clock.
/// </summary>
public sealed class HydrotronicsOsClock : IOsClock
{
    public const string DefaultPath = "/usr/local/bin/hydrotronics-time";
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan EnsureTimeout = TimeSpan.FromSeconds(20);
    private readonly string _path;
    private readonly ILogger _logger;
    private long _unavailableUntilTick;
    private int _loggedRejection;

    public HydrotronicsOsClock(string binaryPath, ILogger logger)
    {
        _path = string.IsNullOrWhiteSpace(binaryPath) ? DefaultPath : binaryPath;
        _logger = logger;
    }

    public Task<OsClockStatus?> TryStatusAsync(CancellationToken cancellationToken)
        => ReadStatusAsync(cancellationToken);

    public async Task<bool> TryEnableNtpAsync(CancellationToken cancellationToken)
    {
        var result = await RunAsync(["set-ntp", "on"], CommandTimeout, cancellationToken);
        return result is { ExitCode: 0 };
    }

    public async Task<bool> TrySetUtcAsync(DateTimeOffset utc, CancellationToken cancellationToken)
    {
        var stamp = utc.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var result = await RunAsync(["set-utc", stamp], CommandTimeout, cancellationToken);
        return result is { ExitCode: 0 };
    }

    public async Task<bool> TryEnsureSyncAsync(CancellationToken cancellationToken)
    {
        var result = await RunAsync(["ensure-sync"], EnsureTimeout, cancellationToken);
        return result is { ExitCode: 0 };
    }

    public static OsClockStatus? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        bool? ntp = null;
        bool? synced = null;
        DateTimeOffset? utc = null;
        foreach (var raw in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var split = raw.Split('=', 2);
            if (split.Length != 2)
            {
                continue;
            }

            var key = split[0].Trim();
            var value = split[1].Trim();
            switch (key)
            {
                case "NTP":
                    ntp = ParseYes(value);
                    break;
                case "NTPSynchronized":
                    synced = ParseYes(value);
                    break;
                case "UTC" when DateTime.TryParseExact(value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed):
                    utc = new DateTimeOffset(DateTime.SpecifyKind(parsed, DateTimeKind.Utc));
                    break;
            }
        }

        if (ntp is null || synced is null || utc is null)
        {
            return null;
        }

        return new OsClockStatus(ntp.Value, synced.Value, utc.Value);
    }

    private async Task<OsClockStatus?> ReadStatusAsync(CancellationToken cancellationToken)
    {
        var result = await RunAsync(["status"], CommandTimeout, cancellationToken);
        if (result is not { ExitCode: 0 })
        {
            return null;
        }

        return Parse(result.Stdout);
    }

    private async Task<CommandResult?> RunAsync(IReadOnlyList<string> args, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsLinux() || !File.Exists(_path))
        {
            return null;
        }

        if (Environment.TickCount64 < Volatile.Read(ref _unavailableUntilTick))
        {
            return null;
        }

        Process? process = null;
        try
        {
            var start = new ProcessStartInfo
            {
                FileName = "sudo",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            start.ArgumentList.Add("-n");
            start.ArgumentList.Add(_path);
            foreach (var arg in args)
            {
                start.ArgumentList.Add(arg);
            }

            process = new Process { StartInfo = start };
            if (!process.Start())
            {
                MarkUnavailable();
                return null;
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout);
            try
            {
                await process.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                TryKill(process);
                MarkUnavailable();
                return null;
            }
            catch (OperationCanceledException)
            {
                TryKill(process);
                throw;
            }

            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            if (process.ExitCode != 0 && IsSudoRejection(stderr))
            {
                MarkUnavailable();
                if (Interlocked.Exchange(ref _loggedRejection, 1) == 0)
                {
                    _logger.LogInformation("sudo will not run {Path}: {Error}", _path, stderr.Trim());
                }

                return null;
            }

            Volatile.Write(ref _unavailableUntilTick, 0);
            Interlocked.Exchange(ref _loggedRejection, 0);
            return new CommandResult(process.ExitCode, stdout, stderr);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            MarkUnavailable();
            _logger.LogInformation(ex, "System time helper could not be started.");
            return null;
        }
        finally
        {
            process?.Dispose();
        }
    }

    private void MarkUnavailable()
        => Volatile.Write(ref _unavailableUntilTick, Environment.TickCount64 + 30_000);

    private static bool IsSudoRejection(string stderr)
        => stderr.Contains("password is required", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("a password is required", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("not allowed", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("no tty", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("a terminal is required", StringComparison.OrdinalIgnoreCase);

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
        }
    }

    private static bool? ParseYes(string value)
    {
        if (value.Equals("yes", StringComparison.OrdinalIgnoreCase)
            || value.Equals("true", StringComparison.OrdinalIgnoreCase)
            || value == "1")
        {
            return true;
        }

        if (value.Equals("no", StringComparison.OrdinalIgnoreCase)
            || value.Equals("false", StringComparison.OrdinalIgnoreCase)
            || value == "0")
        {
            return false;
        }

        return null;
    }

    private sealed record CommandResult(int ExitCode, string Stdout, string Stderr);
}
