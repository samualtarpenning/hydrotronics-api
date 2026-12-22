using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Hydrotronics.Application.Exceptions;
using Hydrotronics.Infrastructure.Options;
using Microsoft.Extensions.Options;

namespace Hydrotronics.Infrastructure.Camera;

public sealed class CameraFrameSource(IHttpClientFactory httpFactory, IOptions<CameraOptions> options, IFfmpegLocator ffmpeg) : ICameraFrameSource
{
    public async Task<CameraFrame> CaptureAsync(CancellationToken cancellationToken)
    {
        var camera = options.Value;
        if (!camera.SnapshotConfigured)
        {
            throw new CameraUnavailableException("Camera snapshot is not configured. Set Camera:Enabled and Camera:SnapshotUrl.");
        }

        var url = camera.SnapshotUrl!.Trim();
        if (url.StartsWith("rtsp://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("rtsps://", StringComparison.OrdinalIgnoreCase))
        {
            return await CaptureRtspAsync(camera, url, cancellationToken);
        }

        return await CaptureHttpAsync(camera, url, cancellationToken);
    }

    private async Task<CameraFrame> CaptureHttpAsync(CameraOptions camera, string url, CancellationToken cancellationToken)
    {
        var client = httpFactory.CreateClient("camera-snapshot");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        ApplyAuth(request, camera);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new CameraUnavailableException("Camera snapshot authentication failed.");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new CameraUnavailableException($"Camera snapshot returned {(int)response.StatusCode}.");
        }

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (bytes.Length == 0)
        {
            throw new CameraUnavailableException("Camera snapshot was empty.");
        }

        var contentType = response.Content.Headers.ContentType?.MediaType;
        return new CameraFrame(bytes, string.IsNullOrWhiteSpace(contentType) ? "image/jpeg" : contentType);
    }

    private async Task<CameraFrame> CaptureRtspAsync(CameraOptions camera, string url, CancellationToken cancellationToken)
    {
        var binary = ffmpeg.Find() ?? throw new CameraUnavailableException("ffmpeg is required to capture a still from an RTSP SnapshotUrl, and it is not installed.");
        var input = InjectCredentials(url, camera);
        var output = Path.Combine(Path.GetTempPath(), $"hydro-still-{Guid.NewGuid():N}.jpg");
        try
        {
            var start = new ProcessStartInfo
            {
                FileName = binary,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false
            };
            start.ArgumentList.Add("-hide_banner");
            start.ArgumentList.Add("-loglevel");
            start.ArgumentList.Add("error");
            start.ArgumentList.Add("-y");
            start.ArgumentList.Add("-rtsp_transport");
            start.ArgumentList.Add("tcp");
            start.ArgumentList.Add("-i");
            start.ArgumentList.Add(input);
            start.ArgumentList.Add("-frames:v");
            start.ArgumentList.Add("1");
            start.ArgumentList.Add("-q:v");
            start.ArgumentList.Add("2");
            start.ArgumentList.Add(output);

            using var process = Process.Start(start) ?? throw new CameraUnavailableException("ffmpeg did not start.");
            await process.WaitForExitAsync(cancellationToken);
            if (process.ExitCode != 0 || !File.Exists(output))
            {
                var error = await process.StandardError.ReadToEndAsync(cancellationToken);
                throw new CameraUnavailableException(string.IsNullOrWhiteSpace(error) ? "ffmpeg could not capture an RTSP still." : error.Trim());
            }

            var bytes = await File.ReadAllBytesAsync(output, cancellationToken);
            return new CameraFrame(bytes, "image/jpeg");
        }
        finally
        {
            if (File.Exists(output))
            {
                File.Delete(output);
            }
        }
    }

    public static void ApplyAuth(HttpRequestMessage request, CameraOptions camera)
    {
        if (!camera.HasCredentials)
        {
            return;
        }

        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{camera.Username}:{camera.Password}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
    }

    internal static string InjectCredentials(string url, CameraOptions camera)
    {
        if (!camera.HasCredentials || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return url;
        }

        var builder = new UriBuilder(uri)
        {
            UserName = Uri.EscapeDataString(camera.Username ?? ""),
            Password = Uri.EscapeDataString(camera.Password ?? "")
        };
        return builder.Uri.ToString();
    }
}

public sealed class CameraUnavailableException(string message) : Exception(message);
