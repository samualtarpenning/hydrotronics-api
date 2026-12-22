using Hydrotronics.Application.Contracts;
using Hydrotronics.Application.Exceptions;
using Hydrotronics.Infrastructure.Camera;
using Hydrotronics.Infrastructure.Options;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Hydrotronics.Api.Controllers;

[ApiController]
[Route("api/camera")]
public sealed class CameraController(
    CameraCaptureService camera,
    IHttpClientFactory httpFactory,
    IOptions<CameraOptions> options) : ControllerBase
{
    [HttpGet("config")]
    public Task<CameraConfigDto> Config(CancellationToken cancellationToken) => camera.ConfigAsync(cancellationToken);

    [HttpGet("stream")]
    public async Task Stream(CancellationToken cancellationToken)
    {
        var cameraOptions = options.Value;
        if (!cameraOptions.StreamConfigured)
        {
            await WriteUnavailable(StatusCodes.Status503ServiceUnavailable, "Camera stream is not configured. Set Camera:Enabled and Camera:UpstreamStreamUrl.");
            return;
        }

        try
        {
            var client = httpFactory.CreateClient("camera-stream");
            using var request = new HttpRequestMessage(HttpMethod.Get, cameraOptions.UpstreamStreamUrl);
            CameraFrameSource.ApplyAuth(request, cameraOptions);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                await WriteUnavailable(StatusCodes.Status503ServiceUnavailable, $"Camera stream is offline ({(int)response.StatusCode}).");
                return;
            }

            Response.StatusCode = StatusCodes.Status200OK;
            Response.ContentType = response.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";
            Response.Headers.CacheControl = "no-store";
            await using var upstream = await response.Content.ReadAsStreamAsync(cancellationToken);
            await upstream.CopyToAsync(Response.Body, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            if (!Response.HasStarted)
            {
                await WriteUnavailable(StatusCodes.Status503ServiceUnavailable, "Camera stream is offline.");
            }
        }
    }

    [HttpGet("stills")]
    public Task<List<CameraStillDto>> Stills([FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, [FromQuery] string? slot, [FromQuery] int? limit, CancellationToken cancellationToken)
        => camera.ListAsync(from, to, slot, limit, cancellationToken);

    [HttpGet("stills/{id:long}/image")]
    public async Task<IActionResult> Image(long id, CancellationToken cancellationToken)
    {
        var found = await camera.FindImageAsync(id, cancellationToken);
        if (found is null)
        {
            throw new NotFoundException("Camera still not found.");
        }

        var (still, path) = found.Value;
        var etag = camera.ETagFor(still, path);
        if (Request.Headers.IfNoneMatch.ToString().Contains(etag, StringComparison.Ordinal))
        {
            Response.Headers.ETag = etag;
            return StatusCode(StatusCodes.Status304NotModified);
        }

        Response.Headers.ETag = etag;
        Response.Headers.CacheControl = "private, max-age=86400";
        return PhysicalFile(path, still.ContentType, enableRangeProcessing: true);
    }

    [HttpPost("snapshot")]
    public async Task<ActionResult<CameraStillDto>> Snapshot(CancellationToken cancellationToken)
    {
        try
        {
            return await camera.CaptureAsync("manual", null, cancellationToken);
        }
        catch (CameraUnavailableException ex)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new CameraUnavailableDto { Message = ex.Message });
        }
    }

    [HttpGet("timelapse/export")]
    public async Task<IActionResult> Export([FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, [FromQuery] int fps = 8, CancellationToken cancellationToken = default)
    {
        try
        {
            var path = await camera.ExportTimelapseAsync(from, to, fps, cancellationToken);
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.DeleteOnClose);
            return File(stream, "video/mp4", "timelapse.mp4");
        }
        catch (FfmpegMissingException ex)
        {
            return StatusCode(StatusCodes.Status501NotImplemented, new CameraUnavailableDto { Message = ex.Message });
        }
    }

    private async Task WriteUnavailable(int status, string message)
    {
        Response.StatusCode = status;
        Response.ContentType = "application/json";
        await Response.WriteAsJsonAsync(new CameraUnavailableDto { Message = message }, cancellationToken: HttpContext.RequestAborted);
    }
}
