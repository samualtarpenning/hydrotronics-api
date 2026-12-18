using System.Security.Cryptography;
using System.Text;
using Hydrotronics.Infrastructure.Options;
using Hydrotronics.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Hydrotronics.Api.Auth;

public sealed class ApiKeyMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IOptions<AuthOptions> auth, HydrotronicsDbContext db)
    {
        var path = context.Request.Path;
        if (IsAnonymous(path))
        {
            await next(context);
            return;
        }

        if (HttpMethods.IsPost(context.Request.Method) && TryDeviceRoute(path, out var deviceId))
        {
            var device = await db.Devices.AsNoTracking().FirstOrDefaultAsync(item => item.Id == deviceId, context.RequestAborted);
            var provided = context.Request.Headers["X-Device-Key"].ToString();
            if (device is null || !FixedEquals(provided, device.DeviceKey))
            {
                await Reject(context, "Device key was rejected.");
                return;
            }

            await next(context);
            return;
        }

        if (path.StartsWithSegments("/api") || path.StartsWithSegments("/hubs"))
        {
            var provided = context.Request.Headers["X-Api-Key"].ToString();
            if (string.IsNullOrEmpty(provided))
            {
                provided = context.Request.Query["access_token"].ToString();
            }

            if (string.IsNullOrEmpty(provided))
            {
                provided = context.Request.Query["apiKey"].ToString();
            }

            if (!FixedEquals(provided, auth.Value.ApiKey))
            {
                await Reject(context, "API key was rejected.");
                return;
            }
        }

        await next(context);
    }

    private static bool IsAnonymous(PathString path)
        => path == "/" || path.StartsWithSegments("/health") || path.StartsWithSegments("/swagger");

    private static bool TryDeviceRoute(PathString path, out Guid deviceId)
    {
        deviceId = default;
        var text = path.Value ?? "";
        var parts = text.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 4
            && parts[0] == "api"
            && parts[1] == "devices"
            && Guid.TryParse(parts[2], out deviceId)
            && parts[3] is "heartbeat" or "readings";
    }

    private static async Task Reject(HttpContext context, string detail)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await Results.Problem(title: "Unauthorized", detail: detail, statusCode: StatusCodes.Status401Unauthorized).ExecuteAsync(context);
    }

    private static bool FixedEquals(string provided, string expected)
    {
        var left = Encoding.UTF8.GetBytes(provided ?? "");
        var right = Encoding.UTF8.GetBytes(expected ?? "");
        if (left.Length != right.Length)
        {
            CryptographicOperations.FixedTimeEquals(left, left);
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(left, right);
    }
}
