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
        Assert.Contains("/usr/sbin/visudo", installer, StringComparison.Ordinal);
        Assert.Contains("chmod 0440", installer, StringComparison.Ordinal);
        Assert.Contains("printf '%s\\n'", installer, StringComparison.Ordinal);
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

        var dir = Directory.CreateTempSubdirectory("hydro-sudoers-");
        try
        {
            var source = Path.Combine(dir.FullName, "candidate");
            var installed = Path.Combine(dir.FullName, "hydrotronics");
            // A raw string ends before the newline that precedes the closing quotes.
            // sudo-rs visudo rejects the file without that final newline.
            File.WriteAllText(source, """
                samual ALL=(root) NOPASSWD: /usr/local/bin/hydrotronics-update
                samual ALL=(root) NOPASSWD: /usr/local/bin/hydrotronics-time
                hydro ALL=(root) NOPASSWD: /usr/local/bin/hydrotronics-time
                """ + "\n");
            // Ubuntu 26.04's visudo exits 1 for a user-owned 0644 file. Stage the
            // drop-in the way install-updater.sh does, then check that file.
            var visudo = File.Exists("/usr/sbin/visudo") ? "/usr/sbin/visudo" : "visudo";
            var staged = Run("sudo", ["-n", "install", "-o", "root", "-g", "root", "-m", "0440", source, installed]);
            Assert.True(staged.Code == 0, $"sudo install exited {staged.Code}: {staged.Stdout} {staged.Stderr}");
            var check = Run("sudo", ["-n", visudo, "-cf", installed]);
            Assert.True(check.Code == 0, $"visudo -cf exited {check.Code}: {check.Stdout} {check.Stderr}");
        }
        finally
        {
            Run("sudo", ["-n", "rm", "-rf", dir.FullName]);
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
        Assert.True(status.Code == 0, status.Stderr);
        var parsed = HydrotronicsOsClock.Parse(status.Stdout);
        Assert.NotNull(parsed);
        Assert.True(parsed!.NtpEnabled);
        Assert.False(parsed.NtpSynchronized);
        Assert.Equal(new DateTimeOffset(2026, 6, 15, 18, 0, 0, TimeSpan.Zero), parsed.Utc);

        // June 15, 2026 is a Monday. A mismatched weekday must not move the date.
        var mismatched = Run("bash", [script, "status"], fake, ("FAKE_TIME", "Fri 2026-06-15 18:00:00 UTC"));
        Assert.True(mismatched.Code == 0, mismatched.Stderr);
        var mismatchedClock = HydrotronicsOsClock.Parse(mismatched.Stdout);
        Assert.NotNull(mismatchedClock);
        Assert.Equal(new DateTimeOffset(2026, 6, 15, 18, 0, 0, TimeSpan.Zero), mismatchedClock!.Utc);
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
            Write(Path.Combine(Directory, "date"), """
                #!/bin/bash
                # Ubuntu 26.04's uutils date moves an explicit date onto a leading weekday.
                # GNU date does not. This stand-in does the move so the helper is tested
                # against that parser on either coreutils.
                real=/usr/bin/date
                if [[ "$1" == "-u" && "$2" == "-d" ]]; then
                  input="$3"
                  weekday=""
                  rest="$input"
                  if [[ "$input" =~ ^(Sunday|Monday|Tuesday|Wednesday|Thursday|Friday|Saturday|Sun|Mon|Tue|Wed|Thu|Fri|Sat),?[[:space:]]+(.*)$ ]]; then
                    weekday="${BASH_REMATCH[1]}"
                    rest="${BASH_REMATCH[2]}"
                  fi
                  if [[ "$rest" =~ ^([0-9]{4}-[0-9]{2}-[0-9]{2})[[:space:]]+([0-9]{2}:[0-9]{2}:[0-9]{2}) ]]; then
                    stamp="${BASH_REMATCH[1]} ${BASH_REMATCH[2]}"
                  else
                    exit 1
                  fi
                  if [[ -z "$weekday" ]]; then
                    "$real" -u -d "$stamp UTC" +%Y-%m-%d\ %H:%M:%S
                    exit 0
                  fi
                  case "$weekday" in
                    Sun|Sunday) want=7 ;;
                    Mon|Monday) want=1 ;;
                    Tue|Tuesday) want=2 ;;
                    Wed|Wednesday) want=3 ;;
                    Thu|Thursday) want=4 ;;
                    Fri|Friday) want=5 ;;
                    Sat|Saturday) want=6 ;;
                  esac
                  base="$("$real" -u -d "$stamp UTC" +%u)"
                  delta=$(( (want - base + 7) % 7 ))
                  "$real" -u -d "$stamp UTC + ${delta} days" +%Y-%m-%d\ %H:%M:%S
                  exit 0
                fi
                if [[ "$1" == "-u" ]]; then
                  "$real" -u +%Y-%m-%d\ %H:%M:%S
                  exit 0
                fi
                exit 1
                """);
            Write(Path.Combine(Directory, "timedatectl"), """
                #!/bin/bash
                printf '%s\n' "$*" >> "$HYDRO_TIMEDATECTL_LOG"
                if [[ "$1" == "show" ]]; then
                  case "$*" in
                    *NTPSynchronized*) printf '%s\n' "${FAKE_SYNC:-no}" ;;
                    *TimeUSec*) printf '%s\n' "${FAKE_TIME:-Mon 2026-06-15 18:00:00 UTC}" ;;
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
