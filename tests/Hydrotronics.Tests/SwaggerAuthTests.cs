using System.Net;
using System.Text.Json;

namespace Hydrotronics.Tests;

[Collection("api")]
public class SwaggerAuthTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public SwaggerAuthTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task SwaggerJsonExposesApiKeyAndDeviceKeySchemes()
    {
        using var document = await LoadSwaggerAsync();
        var schemes = document.RootElement.GetProperty("components").GetProperty("securitySchemes");

        var apiKey = schemes.GetProperty("ApiKey");
        Assert.Equal("apiKey", apiKey.GetProperty("type").GetString());
        Assert.Equal("header", apiKey.GetProperty("in").GetString());
        Assert.Equal("X-Api-Key", apiKey.GetProperty("name").GetString());

        var deviceKey = schemes.GetProperty("DeviceKey");
        Assert.Equal("apiKey", deviceKey.GetProperty("type").GetString());
        Assert.Equal("header", deviceKey.GetProperty("in").GetString());
        Assert.Equal("X-Device-Key", deviceKey.GetProperty("name").GetString());
    }

    [Fact]
    public async Task SwaggerJsonMapsDevicePushRoutesToDeviceKey()
    {
        using var document = await LoadSwaggerAsync();

        AssertOperationScheme(document, "/api/devices/{id}/readings", "post", "DeviceKey");
        AssertOperationScheme(document, "/api/devices/{id}/heartbeat", "post", "DeviceKey");
        AssertOperationDoesNotUseScheme(document, "/api/devices/{id}/readings", "post", "ApiKey");
        AssertOperationDoesNotUseScheme(document, "/api/devices/{id}/heartbeat", "post", "ApiKey");
    }

    [Fact]
    public async Task SwaggerJsonMapsFrontendRoutesToApiKey()
    {
        using var document = await LoadSwaggerAsync();

        AssertOperationScheme(document, "/api/dashboard", "get", "ApiKey");
        AssertOperationScheme(document, "/api/devices", "get", "ApiKey");
        AssertOperationScheme(document, "/api/devices/{id}", "get", "ApiKey");
        AssertOperationScheme(document, "/api/devices/{id}/health", "get", "ApiKey");
        AssertOperationScheme(document, "/api/readings/current", "get", "ApiKey");
        AssertOperationDoesNotUseScheme(document, "/api/dashboard", "get", "DeviceKey");
        AssertOperationDoesNotUseScheme(document, "/api/devices/{id}/health", "get", "DeviceKey");
    }

    private async Task<JsonDocument> LoadSwaggerAsync()
    {
        using var bare = _factory.CreateClient();
        var response = await bare.GetAsync("/swagger/v1/swagger.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    private static void AssertOperationScheme(JsonDocument document, string path, string method, string scheme)
    {
        var security = OperationSecurity(document, path, method);
        Assert.Contains(security.EnumerateArray(), requirement => requirement.TryGetProperty(scheme, out _));
    }

    private static void AssertOperationDoesNotUseScheme(JsonDocument document, string path, string method, string scheme)
    {
        var security = OperationSecurity(document, path, method);
        Assert.DoesNotContain(security.EnumerateArray(), requirement => requirement.TryGetProperty(scheme, out _));
    }

    private static JsonElement OperationSecurity(JsonDocument document, string path, string method)
    {
        var operation = document.RootElement.GetProperty("paths").GetProperty(path).GetProperty(method);
        Assert.True(operation.TryGetProperty("security", out var security), $"{method.ToUpperInvariant()} {path} is missing security.");
        return security;
    }
}
