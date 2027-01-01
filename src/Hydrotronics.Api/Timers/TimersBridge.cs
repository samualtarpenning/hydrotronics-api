using Hydrotronics.TimersService.Exceptions;
using Hydrotronics.TimersService.Hosting;
using Hydrotronics.TimersService.Options;
using Microsoft.Extensions.DependencyInjection.Extensions;
namespace Hydrotronics.Api.Timers;

public static class TimersBridge
{
    public const string HttpClientName = "TimersService";

    public static bool UseRemote(IConfiguration configuration)
        => !string.IsNullOrWhiteSpace(configuration[$"{TimersServiceOptions.Section}:BaseUrl"]);

    public static void AddTimersBridge(this WebApplicationBuilder builder)
    {
        builder.Services.Configure<TimersServiceOptions>(builder.Configuration.GetSection(TimersServiceOptions.Section));
        var timeout = builder.Configuration.GetValue("TimersService:ProxyTimeoutSeconds", 10);
        builder.Services.AddHttpClient(HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(Math.Clamp(timeout, 1, 60));
        });
        builder.Services.AddHydrotronicsTimers(builder.Configuration, builder.Environment.ContentRootPath);
        if (!UseRemote(builder.Configuration))
        {
            builder.Services.Replace(ServiceDescriptor.Scoped<IActuatorCatalog, MainActuatorCatalog>());
            builder.Services.Replace(ServiceDescriptor.Scoped<IManualOverrideCatalog, MainManualOverrideCatalog>());
            builder.Services.Replace(ServiceDescriptor.Singleton<ITimerRulesChangeSink, ApiTimerRulesChangeSink>());
            builder.Services.Replace(ServiceDescriptor.Singleton<Hydrotronics.Application.Control.IV2TimerControlSource, InProcessV2TimerControlSource>());
            builder.Services.AddHostedService<V2TimerPulseService>();
        }
    }

    public static IMvcBuilder ConfigureTimersParts(this IMvcBuilder mvc, IConfiguration configuration)
    {
        _ = configuration;
        return mvc.AddHydrotronicsTimersControllers();
    }

    public static async Task InitializeTimersBridgeAsync(this WebApplication app)
    {
        if (!UseRemote(app.Configuration))
        {
            await TimersDatabase.InitializeAsync(app.Services, CancellationToken.None);
        }
    }

    public static IApplicationBuilder UseTimersBridge(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            var configuration = context.RequestServices.GetRequiredService<IConfiguration>();
            if (!UseRemote(configuration) || !IsTimersPath(context.Request.Path))
            {
                await next(context);
                return;
            }

            await ForwardAsync(context);
        });
        return app;
    }

    public static bool IsTimersException(Exception? error)
        => error is TimersNotFoundException or TimersConflictException or TimersValidationException;

    public static (int Status, string Title) MapTimersException(Exception error) => error switch
    {
        TimersNotFoundException => (StatusCodes.Status404NotFound, "Not found"),
        TimersConflictException => (StatusCodes.Status409Conflict, "Conflict"),
        TimersValidationException => (StatusCodes.Status400BadRequest, "Invalid request"),
        _ => (StatusCodes.Status500InternalServerError, "Server error")
    };

    private static bool IsTimersPath(PathString path)
    {
        if (path.StartsWithSegments("/api/v2/settings/updates"))
        {
            return false;
        }

        if (path.StartsWithSegments("/api/v2/timers/rules/history"))
        {
            return false;
        }

        return path.StartsWithSegments("/api/v2/timers") || path.StartsWithSegments("/api/v2/settings");
    }

    private static async Task ForwardAsync(HttpContext context)
    {
        var options = context.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<TimersServiceOptions>>().Value;
        var client = context.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient(HttpClientName);
        var target = options.BaseUrl.TrimEnd('/') + context.Request.Path + context.Request.QueryString;
        using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), target);
        if (context.Request.ContentLength > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding"))
        {
            request.Content = new StreamContent(context.Request.Body);
            if (!string.IsNullOrWhiteSpace(context.Request.ContentType))
            {
                request.Content.Headers.TryAddWithoutValidation("Content-Type", context.Request.ContentType);
            }
        }

        foreach (var header in context.Request.Headers)
        {
            if (header.Key.Equals("Host", StringComparison.OrdinalIgnoreCase)
                || header.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)
                || header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!request.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray()) && request.Content is not null)
            {
                request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
            }
        }

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            context.Response.StatusCode = StatusCodes.Status502BadGateway;
            await Results.Problem(title: "Timers service unavailable", detail: "The timers service did not respond.", statusCode: StatusCodes.Status502BadGateway).ExecuteAsync(context);
            return;
        }

        using (response)
        {
            context.Response.StatusCode = (int)response.StatusCode;
            foreach (var header in response.Headers)
            {
                context.Response.Headers[header.Key] = header.Value.ToArray();
            }

            foreach (var header in response.Content.Headers)
            {
                context.Response.Headers[header.Key] = header.Value.ToArray();
            }

            context.Response.Headers.Remove("transfer-encoding");
            await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
        }
    }
}
