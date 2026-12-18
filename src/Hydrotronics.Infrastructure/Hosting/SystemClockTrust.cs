using Hydrotronics.Infrastructure.Options;
using Microsoft.Extensions.Options;

namespace Hydrotronics.Infrastructure.Hosting;

public sealed class ProcessBoot
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
}

public interface IClockTrust
{
    bool IsTrusted { get; }
}

public sealed class SystemClockTrust : IClockTrust
{
    public SystemClockTrust(IOptions<HydrotronicsOptions> options)
    {
        var mode = options.Value.TimeTrust.Trim().ToLowerInvariant();
        IsTrusted = mode switch
        {
            "trusted" or "true" or "yes" => true,
            "untrusted" or "false" or "no" => false,
            _ => Detect()
        };
    }

    public bool IsTrusted { get; }

    private static bool Detect()
    {
        const string synchronized = "/run/systemd/timesync/synchronized";
        if (File.Exists(synchronized))
        {
            var text = File.ReadAllText(synchronized).Trim();
            return text is not "0";
        }

        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "timedatectl",
                Arguments = "show -p NTPSynchronized --value",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            });
            if (process is null || !process.WaitForExit(1500))
            {
                return false;
            }

            var value = process.StandardOutput.ReadToEnd().Trim();
            return value.Equals("yes", StringComparison.OrdinalIgnoreCase) || value == "1";
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
