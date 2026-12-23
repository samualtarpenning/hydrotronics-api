using System.Text.Json;
using System.Text.Json.Nodes;
using Hydrotronics.Application.Updates;
using Hydrotronics.Infrastructure.Updates;
using Hydrotronics.TimersService.Services;

namespace Hydrotronics.Api.Updates;

public sealed class UpdatesSettingsMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, UpdateCoordinator updates, IServiceProvider services)
    {
        var path = context.Request.Path;
        if (HttpMethods.IsGet(context.Request.Method) && path.Equals("/api/v2/settings", StringComparison.OrdinalIgnoreCase))
        {
            await WriteSnapshotAsync(context, updates, services);
            return;
        }

        await next(context);
    }

    private static async Task WriteSnapshotAsync(HttpContext context, UpdateCoordinator updates, IServiceProvider services)
    {
        JsonObject snapshot;
        var configuration = services.GetRequiredService<IConfiguration>();
        var remote = configuration["TimersService:BaseUrl"];
        if (!string.IsNullOrWhiteSpace(remote))
        {
            try
            {
                snapshot = await FetchRemoteSnapshotAsync(context, services, remote);
            }
            catch (OperationCanceledException) when (context.Response.HasStarted)
            {
                return;
            }
        }
        else
        {
            var settings = services.GetRequiredService<SettingsService>();
            var dto = await settings.GetAsync(context.RequestAborted);
            snapshot = JsonSerializer.SerializeToNode(dto, AtomicJson.Json) as JsonObject ?? [];
        }

        var updatesSection = await updates.GetSettingsAsync(context.RequestAborted);
        snapshot["updates"] = JsonSerializer.SerializeToNode(updatesSection, AtomicJson.Json);
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "application/json; charset=utf-8";
        await context.Response.WriteAsync(snapshot.ToJsonString(AtomicJson.Json), context.RequestAborted);
    }

    private static async Task<JsonObject> FetchRemoteSnapshotAsync(HttpContext context, IServiceProvider services, string baseUrl)
    {
        var factory = services.GetRequiredService<IHttpClientFactory>();
        var client = factory.CreateClient(Hydrotronics.Api.Timers.TimersBridge.HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, baseUrl.TrimEnd('/') + "/api/v2/settings");
        foreach (var header in context.Request.Headers)
        {
            if (header.Key.Equals("Host", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            request.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
        }

        using var response = await client.SendAsync(request, context.RequestAborted);
        var json = await response.Content.ReadAsStringAsync(context.RequestAborted);
        if (!response.IsSuccessStatusCode)
        {
            context.Response.StatusCode = (int)response.StatusCode;
            context.Response.ContentType = response.Content.Headers.ContentType?.ToString() ?? "application/json";
            await context.Response.WriteAsync(json, context.RequestAborted);
            throw new OperationCanceledException("settings snapshot already written");
        }

        return JsonNode.Parse(json) as JsonObject ?? [];
    }
}
