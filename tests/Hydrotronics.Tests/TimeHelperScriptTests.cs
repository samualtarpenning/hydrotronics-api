using System.Diagnostics;
using Hydrotronics.Infrastructure.Hosting;

namespace Hydrotronics.Tests;

public class TimeHelperScriptTests
{
    [Fact]
    public void ScriptsPassBashSyntaxCheck()
    {
        var root = RepoRoot();
        Assert.Equal(0, Run("bash", ["-n", Path.Combine(root, "deploy/hydrotronics-time.sh")]).Code);
        Assert.Equal(0, Run("bash", ["-n", Path.Combine(root, "deploy/install-updater.sh")]).Code);
    }

    [Fact]
    public void InstallerGrantsOnlyTheTimeHelperAndInstallsTheHourlyTimer()
    {
        var root = RepoRoot();
        var installer = File.ReadAllText(Path.Combine(root, "deploy/install-updater.sh"));
        Assert.Contains("HYDROTRONICS_UPDATER_DEST:-/usr/local/bin/hydrotronics-update", installer, StringComparison.Ordinal);
        Assert.Contains("samual ALL=(root) NOPASSWD: ${dest}", installer, StringComparison.Ordinal);
        Assert.Contains("HYDROTRONICS_TIME_DEST:-/usr/local/bin/hydrotronics-time", installer, StringComparison.Ordinal);
        Assert.Contains("samual ALL=(root) NOPASSWD: ${time_dest}", installer, StringComparison.Ordinal);
        Assert.Contains("hydro ALL=(root) NOPASSWD: ${time_dest}", installer, StringComparison.Ordinal);
        Assert.Contains("visudo -cf", installer, StringComparison.Ordinal);
        Assert.Contains("systemd-timesyncd", installer, StringComparison.Ordinal);
        Assert.Contains("chrony", installer, StringComparison.Ordinal);
        Assert.Contains("hydrotronics-time-sync.timer", installer, StringComparison.Ordinal);

        var service = File.ReadAllText(Path.Combine(root, "deploy/hydrotronics-time-sync.service"));
        var timer = File.ReadAllText(Path.Combine(root, "deploy/hydrotronics-time-sync.timer"));
        Assert.Contains("Type=oneshot", service, StringComparison.Ordinal);
        Assert.Contains("ExecStart=/usr/local/bin/hydrotronics-time ensure-sync", service, StringComparison.Ordinal);
        Assert.Contains("OnBootSec=30s", timer, StringComparison.Ordinal);
        Assert.Contains("OnUnitActiveSec=1h", timer, StringComparison.Ordinal);
        Assert.Contains("Persistent=true", timer, StringComparison.Ordinal);
        Assert.Contains("hydrotronics-time-sync.service", timer, StringComparison.Ordinal);

        var sudoers = Path.Combine(Path.GetTempPath(), $"hydro-sudoers-{Guid.NewGuid():N}");
        File.WriteAllText(sudoers, """
            samual ALL=(root) NOPASSWD: /usr/local/bin/hydrotronics-update
            samual ALL=(root) NOPASSWD: /usr/local/bin/hydrotronics-time
            hydro ALL=(root) NOPASSWD: /usr/local/bin/hydrotronics-time
            """);
        try
        {
            var check = Run("visudo", ["-cf", sudoers]);
            Assert.Equal(0, check.Code);
        }
        finally
        {
            File.Delete(sudoers);
        }
    }

    [Fact]
    public void SystemTimeMigrationEnablesNtpOnExistingRows()
    {
        var root = RepoRoot();
        var files = Directory.GetFiles(Path.Combine(root, "src/Hydrotronics.Infrastructure/Persistence/Migrations"), "*SystemTime.cs")
            .Where(path => !path.EndsWith(".Designer.cs", StringComparison.Ordinal))
            .ToArray();
        var text = File.ReadAllText(Assert.Single(files));
        Assert.Contains("name: \"NtpEnabled\"", text, StringComparison.Ordinal);
        Assert.Contains("defaultValue: true", text, StringComparison.Ordinal);
        Assert.Contains("name: \"ManualUtcOffsetTicks\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public void StatusAndSetCommandsValidateArgumentsAndEmitUtc()
    {
        using var fake = new FakeBin();
        var script = Path.Combine(RepoRoot(), "deploy/hydrotronics-time.sh");

        var missing = Run("bash", [script], fake);
        Assert.NotEqual(0, missing.Code);
        Assert.False(File.Exists(fake.TimeLog));

        var badStamp = Run("bash", [script, "set-utc", "2026-06-15T18:00:00"], fake);
        Assert.NotEqual(0, badStamp.Code);
        var shortStamp = Run("bash", [script, "set-utc", "2026-06-15 18:00"], fake);
        Assert.NotEqual(0, shortStamp.Code);
        var zoned = Run("bash", [script, "set-utc", "2026-06-15 18:00:00Z"], fake);
        Assert.NotEqual(0, zoned.Code);
        Assert.False(File.Exists(fake.TimeLog));

        var off = Run("bash", [script, "set-ntp", "off"], fake);
        Assert.NotEqual(0, off.Code);
        Assert.False(File.Exists(fake.TimeLog));

        var on = Run("bash", [script, "set-ntp", "on"], fake);
        Assert.Equal(0, on.Code);
        Assert.Contains("set-ntp true", File.ReadAllText(fake.TimeLog), StringComparison.Ordinal);

        File.Delete(fake.TimeLog);
        var set = Run("bash", [script, "set-utc", "2026-06-15 18:00:00"], fake);
        Assert.Equal(0, set.Code);
        var setLog = File.ReadAllText(fake.TimeLog);
        Assert.Contains("set-ntp false", setLog, StringComparison.Ordinal);
        Assert.Contains("set-time 2026-06-15 18:00:00 UTC", setLog, StringComparison.Ordinal);

        File.Delete(fake.TimeLog);
        var status = Run("bash", [script, "status"], fake);
        Assert.Equal(0, status.Code);
        var parsed = HydrotronicsOsClock.Parse(status.Stdout);
        Assert.NotNull(parsed);
        Assert.True(parsed!.NtpEnabled);
        Assert.False(parsed.NtpSynchronized);
        Assert.Equal(new DateTimeOffset(2026, 6, 15, 18, 0, 0, TimeSpan.Zero), parsed.Utc);
    }

    [Fact]
    public void EnsureSyncLeavesManualTimeAloneAndNudgesAnUnsyncedNtpClock()
    {
        using var fake = new FakeBin();
        var script = Path.Combine(RepoRoot(), "deploy/hydrotronics-time.sh");

        var extra = Run("bash", [script, "ensure-sync", "now"], fake);
        Assert.NotEqual(0, extra.Code);
        Assert.False(File.Exists(fake.SystemLog));

        var manual = Run("bash", [script, "ensure-sync"], fake, ("FAKE_NTP", "no"), ("FAKE_SYNC", "no"));
        Assert.Equal(0, manual.Code);
        Assert.False(File.Exists(fake.SystemLog));

        var synced = Run("bash", [script, "ensure-sync"], fake, ("FAKE_NTP", "yes"), ("FAKE_SYNC", "yes"));
        Assert.Equal(0, synced.Code);
        Assert.False(File.Exists(fake.SystemLog));

        var nudge = Run("bash", [script, "ensure-sync"], fake, ("FAKE_NTP", "yes"), ("FAKE_SYNC", "no"));
        Assert.Equal(0, nudge.Code);
        var timesync = File.ReadAllText(fake.SystemLog);
        Assert.Contains("enable systemd-timesyncd.service", timesync, StringComparison.Ordinal);
        Assert.Contains("restart systemd-timesyncd.service", timesync, StringComparison.Ordinal);
        Assert.DoesNotContain("restart chrony", timesync, StringComparison.Ordinal);

        File.Delete(fake.SystemLog);
        var chrony = Run("bash", [script, "ensure-sync"], fake, ("FAKE_NTP", "yes"), ("FAKE_SYNC", "no"), ("FAKE_CHRONY", "yes"));
        Assert.Equal(0, chrony.Code);
        var chronyLog = File.ReadAllText(fake.SystemLog);
        Assert.Contains("restart chrony.service", chronyLog, StringComparison.Ordinal);
        Assert.DoesNotContain("systemd-timesyncd", chronyLog, StringComparison.Ordinal);

        File.Delete(fake.SystemLog);
        var offline = Run("bash", [script, "ensure-sync"], fake, ("FAKE_NTP", "yes"), ("FAKE_SYNC", "no"), ("FAKE_SYSTEMCTL_FAIL", "yes"));
        Assert.Equal(0, offline.Code);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "deploy", "hydrotronics-time.sh")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not find the repository root.");
    }

    private static (int Code, string Stdout, string Stderr) Run(string file, string[] args, FakeBin? fake = null, params (string Name, string Value)[] env)
    {
        var start = new ProcessStartInfo
        {
            FileName = file,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        if (fake is not null)
        {
            start.Environment["PATH"] = fake.Directory + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
            start.Environment["HYDRO_TIMEDATECTL_LOG"] = fake.TimeLog;
            start.Environment["HYDRO_SYSTEMCTL_LOG"] = fake.SystemLog;
            start.Environment["FAKE_NTP"] = "yes";
            start.Environment["FAKE_SYNC"] = "no";
            start.Environment["FAKE_CHRONY"] = "no";
            start.Environment["FAKE_SYSTEMCTL_FAIL"] = "no";
        }

        foreach (var (name, value) in env)
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {file}.");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout, stderr);
    }

    private sealed class FakeBin : IDisposable
    {
        public string Directory { get; } = Path.Combine(Path.GetTempPath(), $"hydro-bin-{Guid.NewGuid():N}");
        public string TimeLog => Path.Combine(Directory, "timedatectl.log");
        public string SystemLog => Path.Combine(Directory, "systemctl.log");

        public FakeBin()
        {
            System.IO.Directory.CreateDirectory(Directory);
            Write(Path.Combine(Directory, "timedatectl"), """
                #!/bin/bash
                printf '%s\n' "$*" >> "$HYDRO_TIMEDATECTL_LOG"
                if [[ "$1" == "show" ]]; then
                  case "$*" in
                    *NTPSynchronized*) printf '%s\n' "${FAKE_SYNC:-no}" ;;
                    *TimeUSec*) printf '%s\n' 'Fri 2026-06-15 18:00:00 UTC' ;;
                    *) printf '%s\n' "${FAKE_NTP:-yes}" ;;
                  esac
                fi
                exit 0
                """);
            Write(Path.Combine(Directory, "systemctl"), """
                #!/bin/bash
                printf '%s\n' "$*" >> "$HYDRO_SYSTEMCTL_LOG"
                if [[ "$1" == "is-enabled" ]]; then
                  if [[ "$2" == "chrony.service" || "$2" == "chronyd.service" ]] && [[ "${FAKE_CHRONY:-no}" == "yes" ]]; then
                    exit 0
                  fi
                  exit 1
                fi
                if [[ "${FAKE_SYSTEMCTL_FAIL:-no}" == "yes" ]]; then
                  exit 1
                fi
                exit 0
                """);
        }

        public void Dispose()
        {
            if (System.IO.Directory.Exists(Directory))
            {
                System.IO.Directory.Delete(Directory, recursive: true);
            }
        }

        private static void Write(string path, string body)
        {
            File.WriteAllText(path, body);
            using var chmod = Process.Start(new ProcessStartInfo
            {
                FileName = "chmod",
                ArgumentList = { "755", path },
                UseShellExecute = false
            }) ?? throw new InvalidOperationException("Could not chmod the fake command.");
            chmod.WaitForExit();
        }
    }
}
