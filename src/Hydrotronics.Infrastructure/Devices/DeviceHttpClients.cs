using System.Net;
using Hydrotronics.Infrastructure.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Polly;

namespace Hydrotronics.Infrastructure.Devices;

public static class DeviceHttpClients
{
    public static readonly TimeSpan TotalTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan OverrideBudget = TimeSpan.FromSeconds(8);
    public static readonly TimeSpan CommandBackoff = TimeSpan.FromSeconds(15);

    public static void ConfigureResilience(HttpStandardResilienceOptions options, HydrotronicsOptions hydro)
    {
        var attempt = TimeSpan.FromSeconds(Math.Clamp(hydro.HttpTimeoutSeconds, 1, 10));
        options.AttemptTimeout.Timeout = attempt;
        options.TotalRequestTimeout.Timeout = TotalTimeout;
        options.Retry.MaxRetryAttempts = 2;
        options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(30);
        // An empty 500 from GET /api/status is how Samual's board says the route
        // is not implemented. Retrying it on every poll treats a missing route as
        // a down board and can open the shared circuit, which then blocks /getdata.
        // 4xx responses, including relay 400 "bad json", are not retried.
        options.Retry.ShouldHandle = args => new ValueTask<bool>(ShouldRetry(args.Outcome, args.Context));
        options.CircuitBreaker.ShouldHandle = args => new ValueTask<bool>(IsDeviceTransportFailure(args.Outcome, args.Context));
    }

    public static ServiceProvider CreateTestProvider(HttpMessageHandler handler, HydrotronicsOptions? hydro = null)
    {
        hydro ??= new HydrotronicsOptions();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpClient<Esp8266Client>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => handler)
            .AddStandardResilienceHandler(options => ConfigureResilience(options, hydro));
        return services.BuildServiceProvider();
    }

    internal static bool ShouldRetry(Outcome<HttpResponseMessage> outcome, ResilienceContext context)
    {
        if (outcome.Result is { } response)
        {
            var code = (int)response.StatusCode;
            if (code is >= 400 and < 500)
            {
                return false;
            }
        }

        return IsDeviceTransportFailure(outcome, context);
    }

    internal static bool IsDeviceTransportFailure(Outcome<HttpResponseMessage> outcome, ResilienceContext context)
    {
        if (outcome.Result?.StatusCode is HttpStatusCode.InternalServerError or HttpStatusCode.NotImplemented
            && context.GetRequestMessage()?.RequestUri?.AbsolutePath == "/api/status")
        {
            return false;
        }

        return HttpClientResiliencePredicates.IsTransient(outcome);
    }
}
