using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Hydrotronics.Api.Auth;

public sealed class ApiKeySecurityOperationFilter : IOperationFilter
{
    public const string ApiKeyScheme = "ApiKey";
    public const string DeviceKeyScheme = "DeviceKey";

    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var scheme = IsDevicePush(context) ? DeviceKeyScheme : ApiKeyScheme;
        operation.Security =
        [
            new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference(scheme, context.Document)] = []
            }
        ];
    }

    internal static bool IsDevicePush(OperationFilterContext context)
    {
        if (!string.Equals(context.ApiDescription.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var path = (context.ApiDescription.RelativePath ?? "").Split('?', 2)[0].Trim('/');
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 4
            && parts[0].Equals("api", StringComparison.OrdinalIgnoreCase)
            && parts[1].Equals("devices", StringComparison.OrdinalIgnoreCase)
            && parts[3] is "heartbeat" or "readings";
    }
}
