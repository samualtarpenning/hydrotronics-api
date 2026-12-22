namespace Hydrotronics.Infrastructure.Camera;

public sealed record CameraFrame(byte[] Bytes, string ContentType);

public interface ICameraFrameSource
{
    Task<CameraFrame> CaptureAsync(CancellationToken cancellationToken);
}

public interface IFfmpegLocator
{
    string? Find();
}

public sealed class PathFfmpegLocator : IFfmpegLocator
{
    public string? Find()
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return File.Exists("/usr/bin/ffmpeg") ? "/usr/bin/ffmpeg" : null;
    }
}
