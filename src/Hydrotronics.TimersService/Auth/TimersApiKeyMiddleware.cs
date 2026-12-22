using System.Security.Cryptography;
using System.Text;
using Hydrotronics.TimersService.Options;
using Microsoft.Extensions.Options;

namespace Hydrotronics.TimersService.Auth;

public sealed class TimersApiKeyMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IOptions<TimersAuthOptions> auth)
    {
        var path = context.Request.Path;
        if (IsAnonymous(path))
        {
            await next(context);
            return;
        }

        if (path.StartsWithSegments("/api"))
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

            if (string.IsNullOrEmpty(auth.Value.ApiKey) || !FixedEquals(provided, auth.Value.ApiKey))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await Results.Problem(title: "Unauthorized", detail: "API key was rejected.", statusCode: StatusCodes.Status401Unauthorized).ExecuteAsync(context);
                return;
            }
        }

        await next(context);
    }

    private static bool IsAnonymous(PathString path)
        => path == "/" || path.StartsWithSegments("/health") || path.StartsWithSegments("/swagger");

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
