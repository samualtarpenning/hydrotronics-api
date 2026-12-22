using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Hydrotronics.TimersService.Auth;

public sealed class TimersApiKeyOperationFilter : IOperationFilter
{
    public const string ApiKeyScheme = "ApiKey";

    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        operation.Security =
        [
            new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference(ApiKeyScheme, context.Document)] = []
            }
        ];
    }
}
