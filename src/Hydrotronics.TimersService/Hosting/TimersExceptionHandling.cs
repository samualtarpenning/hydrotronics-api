using Hydrotronics.TimersService.Exceptions;
using Microsoft.AspNetCore.Mvc;

namespace Hydrotronics.TimersService.Hosting;

public static class TimersExceptionHandling
{
    public static bool IsTimersException(Exception? error)
        => error is TimersNotFoundException or TimersConflictException or TimersValidationException;

    public static async Task WriteAsync(HttpContext context, Exception error, ILogger logger)
    {
        var (status, title) = error switch
        {
            TimersNotFoundException => (StatusCodes.Status404NotFound, "Not found"),
            TimersConflictException => (StatusCodes.Status409Conflict, "Conflict"),
            TimersValidationException => (StatusCodes.Status400BadRequest, "Invalid request"),
            _ => (StatusCodes.Status500InternalServerError, "Server error")
        };

        if (status == StatusCodes.Status409Conflict)
        {
            logger.LogWarning(error, "Timers request conflict.");
        }
        else if (status is StatusCodes.Status400BadRequest or StatusCodes.Status404NotFound)
        {
            logger.LogInformation(error, "Timers request rejected with {Status}.", status);
        }
        else
        {
            logger.LogError(error, "Unhandled request error.");
        }

        if (error is TimersValidationException { Errors: { Count: > 0 } validationErrors })
        {
            var problem = new ValidationProblemDetails(validationErrors.ToDictionary(pair => pair.Key, pair => pair.Value))
            {
                Title = title,
                Status = status,
                Detail = error.Message
            };
            context.Response.StatusCode = status;
            await context.Response.WriteAsJsonAsync(problem);
            return;
        }

        var extensions = new Dictionary<string, object?>();
        if (error is TimersConflictException conflict)
        {
            if (conflict.ConflictingRuleIds.Count > 0)
            {
                extensions["conflictingRuleIds"] = conflict.ConflictingRuleIds;
            }

            if (conflict.Errors is { Count: > 0 })
            {
                extensions["errors"] = conflict.Errors;
            }
        }

        await Results.Problem(
            title: title,
            detail: status == StatusCodes.Status500InternalServerError ? "The request failed." : error.Message,
            statusCode: status,
            extensions: extensions.Count == 0 ? null : extensions).ExecuteAsync(context);
    }
}

public sealed class TimersExceptionMiddleware(RequestDelegate next, ILogger<TimersExceptionMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (Exception error) when (TimersExceptionHandling.IsTimersException(error) && IsTimersPath(context.Request.Path))
        {
            if (context.Response.HasStarted)
            {
                throw;
            }

            await TimersExceptionHandling.WriteAsync(context, error, logger);
        }
    }

    private static bool IsTimersPath(PathString path)
        => path.StartsWithSegments("/api/v2/timers") || path.StartsWithSegments("/api/v2/settings");
}
