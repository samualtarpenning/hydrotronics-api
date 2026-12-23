using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Hydrotronics.TimersService.Auth;

public sealed class TimersOpenApiOperationFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var path = "/" + (context.ApiDescription.RelativePath ?? "").Split('?', 2)[0].Trim('/');
        var method = context.ApiDescription.HttpMethod ?? "";
        operation.Summary ??= Summary(method, path);
        operation.Description ??= Description(method, path);
    }

    private static string? Summary(string method, string path) => (method.ToUpperInvariant(), path) switch
    {
        ("GET", "/api/v2/timers/rules") => "List v2 timer rules",
        ("POST", "/api/v2/timers/rules") => "Create a v2 timer rule",
        ("POST", "/api/v2/timers/rules/batch") => "Create timer rules in one atomic batch",
        ("GET", "/api/v2/timers/preview") => "Preview a day's winning intervals and full-day segments",
        ("GET", "/api/v2/timers/evaluate") => "Evaluate desired device state at one UTC instant",
        ("PUT", "/api/v2/timers/rules/{id}") => "Replace a v2 timer rule",
        ("PATCH", "/api/v2/timers/rules/{id}/enabled") => "Enable or disable a v2 timer rule",
        ("DELETE", "/api/v2/timers/rules/{id}") => "Delete a v2 timer rule",
        ("GET", "/api/v2/settings") => "Read the unified settings snapshot",
        ("PUT", "/api/v2/settings/{section}") => "Partially update one settings section",
        _ => null
    };

    private static string? Description(string method, string path) => (method.ToUpperInvariant(), path) switch
    {
        ("POST", "/api/v2/timers/rules") or ("PUT", "/api/v2/timers/rules/{id}") =>
            "daysOfWeek accepts full names, 3-letter abbreviations in any case, and ISO numbers (Monday=1 … Sunday=7). Responses always use full English day names. actuatorId may be omitted or set to an unknown token such as act-lights; the server then stores the real actuator for deviceKind. light and lights are the same kind. Overlapping enabled rules on the same device return 409 with conflictingRuleIds.",
        ("POST", "/api/v2/timers/rules/batch") =>
            "Body: { rules, replaceExisting: none|all|devices|devicesAndDays, dryRun }. Maximum 100 rules. Validation runs first, including overlaps against the post-replace state. Success is 200 { created, updated, deleted, dryRun }. Invalid fields return 400 ValidationProblemDetails keyed rules[i].field. Overlaps return 409 with conflicting indexes in errors.",
        ("GET", "/api/v2/timers/preview") =>
            "devices[].intervals is unchanged. devices[].segments covers 0..86400 for each device. Gaps use source default and on=false. For today's date, active manual overrides are layered on top with source override.",
        _ => path.StartsWith("/api/v2/", StringComparison.OrdinalIgnoreCase)
            ? "Requires X-Api-Key. JSON is camelCase. Hosted in-process by the main API when TimersService:BaseUrl is empty."
            : null
    };
}
