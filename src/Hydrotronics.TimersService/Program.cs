using System.Text.Json;
using System.Text.Json.Serialization;
using Hydrotronics.TimersService.Auth;
using Hydrotronics.TimersService.Exceptions;
using Hydrotronics.TimersService.Hosting;
using Hydrotronics.TimersService.Options;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.OpenApi;

namespace Hydrotronics.TimersService;

public class Program
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.WebHost.UseUrls(builder.Configuration["Urls"] ?? TimersServiceOptions.DefaultListenUrl);
        builder.Services.AddHydrotronicsTimers(builder.Configuration, builder.Environment.ContentRootPath);
        builder.Services.AddControllers()
            .AddHydrotronicsTimersControllers()
            .AddJsonOptions(options => ConfigureJson(options.JsonSerializerOptions));
        builder.Services.ConfigureHttpJsonOptions(options => ConfigureJson(options.SerializerOptions));
        builder.Services.AddProblemDetails();
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc("v2", new OpenApiInfo { Title = "Hydrotronics Timers", Version = "v2" });
            options.AddSecurityDefinition(TimersApiKeyOperationFilter.ApiKeyScheme, new OpenApiSecurityScheme
            {
                Name = "X-Api-Key",
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Description = "Frontend API key for /api/v2 routes"
            });
            options.OperationFilter<TimersApiKeyOperationFilter>();
        });

        var app = builder.Build();
        await TimersDatabase.InitializeAsync(app.Services, CancellationToken.None);

        app.UseExceptionHandler(handler => handler.Run(async context =>
        {
            var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
            var (status, title) = error switch
            {
                TimersNotFoundException => (StatusCodes.Status404NotFound, "Not found"),
                TimersConflictException => (StatusCodes.Status409Conflict, "Conflict"),
                TimersValidationException => (StatusCodes.Status400BadRequest, "Invalid request"),
                _ => (StatusCodes.Status500InternalServerError, "Server error")
            };
            if (status == StatusCodes.Status500InternalServerError)
            {
                app.Logger.LogError(error, "Unhandled request error.");
            }

            await Results.Problem(title: title, detail: status == 500 ? "The request failed." : error?.Message, statusCode: status).ExecuteAsync(context);
        }));
        app.UseMiddleware<TimersApiKeyMiddleware>();
        if (app.Configuration.GetValue("Swagger:Enabled", true))
        {
            app.UseSwagger();
            app.UseSwaggerUI(options => options.SwaggerEndpoint("/swagger/v2/swagger.json", "Hydrotronics Timers v2"));
        }

        app.MapGet("/", () => Results.Redirect("/swagger"));
        app.MapHealthChecks("/health");
        app.MapControllers();
        await app.RunAsync();
    }

    public static void ConfigureJson(JsonSerializerOptions options)
    {
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    }
}
