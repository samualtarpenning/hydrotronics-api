using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Hydrotronics.Application.Alerts;
using Hydrotronics.Application.Devices;
using Hydrotronics.Application.Metrics;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure;
using Hydrotronics.Infrastructure.Devices;
using Hydrotronics.Infrastructure.Seed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;

namespace Hydrotronics.Tests;

public class AirQualityContractTests
{
    [Fact]
    public void AirQualityStaysCountsAndDoesNotStandInForVocOrCo2()
    {
        Assert.True(SensorMetricParser.TryParse("air_quality", out var metric));
        Assert.Equal(SensorMetric.AirQuality, metric);
        Assert.True(SensorMetricParser.TryParse("airQuality", out metric));
        Assert.Equal(SensorMetric.AirQuality, metric);
        Assert.Equal("airQuality", SensorMetricParser.Canonical(SensorMetric.AirQuality));
        Assert.Equal("vocIndex", SensorMetricParser.Canonical(SensorMetric.VocIndex));
        Assert.Equal("co2", SensorMetricParser.Canonical(SensorMetric.Co2));
        Assert.Equal("counts", SensorMetricParser.Unit(SensorMetric.AirQuality));
        Assert.Equal("counts", SensorMetricParser.StoredUnit(SensorMetric.AirQuality, null));
        Assert.Equal("counts", SensorMetricParser.StoredUnit(SensorMetric.AirQuality, "ppm"));
        Assert.Equal("counts", SensorMetricParser.StoredUnit(SensorMetric.AirQuality, "index"));
        Assert.Equal("index", SensorMetricParser.Unit(SensorMetric.VocIndex));
        Assert.Equal("ppm", SensorMetricParser.Unit(SensorMetric.Co2));
        Assert.Equal("C", SensorMetricParser.StoredUnit(SensorMetric.Temperature, "C"));

        var onlyAir = new HashSet<SensorMetric> { SensorMetric.AirQuality };
        Assert.False(ParameterSensors.IsMeasurable("voc_index", onlyAir));
        Assert.False(ParameterSensors.IsMeasurable("co2_ppm", onlyAir));
        Assert.True(ParameterSensors.IsMeasurable("voc_index", new HashSet<SensorMetric> { SensorMetric.VocIndex }));
        Assert.True(ParameterSensors.IsMeasurable("co2_ppm", new HashSet<SensorMetric> { SensorMetric.Co2 }));
        Assert.Equal(SensorMetric.VocIndex, ParameterSensors.PrimaryMetric("voc_index"));
        Assert.Equal(SensorMetric.Co2, ParameterSensors.PrimaryMetric("co2_ppm"));
    }

    [Fact]
    public void GetDataConvertsFahrenheitAndSkipsWarmupAndFailedDht()
    {
        var ready = GetDataAdapter.ToReadings(new GetDataPayload(72.3, 55.9, 312, "counts", false, true));
        var temperature = ready.Single(item => item.Metric == "temperature");
        Assert.Equal(GetDataAdapter.FahrenheitToCelsius(72.3), temperature.Value);
        Assert.NotEqual(72.3, temperature.Value);
        Assert.Equal("C", temperature.Unit);
        Assert.Null(temperature.Error);
        Assert.Equal(55.9, ready.Single(item => item.Metric == "humidity").Value);
        var air = ready.Single(item => item.Metric == "air_quality");
        Assert.Equal(312, air.Value);
        Assert.Equal("counts", air.Unit);
        Assert.Null(air.Error);

        var observed = GetDataAdapter.ToReadings(new GetDataPayload(74.7, 29.5, 16, "counts", false, true));
        var observedTemperature = GetDataAdapter.FahrenheitToCelsius(74.7);
        Assert.Equal(observedTemperature, observed.Single(item => item.Metric == "temperature").Value);
        Assert.InRange(observedTemperature, 0, 50);
        Assert.NotEqual(74.7, observedTemperature);
        Assert.Equal(29.5, observed.Single(item => item.Metric == "humidity").Value);
        Assert.Equal(16, observed.Single(item => item.Metric == "air_quality").Value);
        var now = DateTimeOffset.Parse("2026-12-18T02:12:00Z");
        Assert.Null(Fault(SensorMetric.Temperature, observedTemperature, 0, 50, now, expectChange: true, rate: 1));
        Assert.Null(Fault(SensorMetric.Humidity, 29.5, 20, 80, now, expectChange: true, rate: null));
        Assert.Null(Fault(SensorMetric.AirQuality, 16, 0, 1023, now, expectChange: false, rate: null));

        var warmup = GetDataAdapter.ToReadings(new GetDataPayload(70, 50, 800, "ppm", true, true));
        var warmingAir = warmup.Single(item => item.Metric == "air_quality");
        Assert.Null(warmingAir.Value);
        Assert.Equal(GetDataAdapter.WarmingUp, warmingAir.Error);
        Assert.Equal("counts", warmingAir.Unit);
        Assert.Equal(GetDataAdapter.FahrenheitToCelsius(70), warmup.Single(item => item.Metric == "temperature").Value);

        var failed = GetDataAdapter.ToReadings(new GetDataPayload(72.3, 55.9, 300, "counts", false, false));
        Assert.Null(failed.Single(item => item.Metric == "temperature").Value);
        Assert.Equal(GetDataAdapter.DhtReadFailed, failed.Single(item => item.Metric == "temperature").Error);
        Assert.Null(failed.Single(item => item.Metric == "humidity").Value);
        Assert.Equal(GetDataAdapter.DhtReadFailed, failed.Single(item => item.Metric == "humidity").Error);
        Assert.Equal(300, failed.Single(item => item.Metric == "air_quality").Value);

        var unread = GetDataAdapter.ToReadings(new GetDataPayload(32, 40, null, null, false, true));
        Assert.Equal(0, unread.Single(item => item.Metric == "temperature").Value);
        Assert.Null(unread.Single(item => item.Metric == "air_quality").Value);
        Assert.Equal(GetDataAdapter.NotReadYet, unread.Single(item => item.Metric == "air_quality").Error);
    }

    private static SensorFaultKind? Fault(SensorMetric metric, double value, double min, double max, DateTimeOffset now, bool expectChange, double? rate)
        => SensorFaultDetector.Detect(new FaultInput(
            metric,
            value,
            now,
            now,
            now,
            120,
            min,
            max,
            [new SamplePoint(now, value)],
            expectChange,
            1,
            60,
            rate));
}

public class Esp8266PollTests
{
    [Fact]
    public async Task MissingStatusUsesGetDataInFahrenheit()
    {
        var handler = new ScriptHandler();
        handler.Enqueue(_ => Text(HttpStatusCode.NotFound, ""));
        handler.Enqueue(_ => Text(HttpStatusCode.OK, """{"temperature": 72.3, "humidity": 55.9, "airQuality": 312, "airQualityUnit": "counts", "airQualityWarmup": false, "dhtOk": true}"""));
        var result = await Poll(handler, DeviceRole.SensorNode);

        Assert.Equal(["/api/status", "/getdata"], handler.Paths);
        Assert.All(handler.Keys, key => Assert.Equal("board-key", key));
        Assert.True(result.Success);
        Assert.Null(result.Firmware);
        var temperature = result.Readings.Single(item => item.Metric == "temperature");
        Assert.Equal(GetDataAdapter.FahrenheitToCelsius(72.3), temperature.Value);
        Assert.NotEqual(72.3, temperature.Value);
        Assert.Equal("C", temperature.Unit);
        Assert.Equal(55.9, result.Readings.Single(item => item.Metric == "humidity").Value);
        var air = result.Readings.Single(item => item.Metric == "air_quality");
        Assert.Equal(312, air.Value);
        Assert.Equal("counts", air.Unit);
        Assert.Null(air.Error);
    }

    [Fact]
    public async Task WarmupAndFailedDhtAreNotNumericSamples()
    {
        var handler = new ScriptHandler();
        handler.Enqueue(_ => Text(HttpStatusCode.NotFound, ""));
        handler.Enqueue(_ => Text(HttpStatusCode.OK, """{"temperature": 68.0, "humidity": 40.0, "airQuality": 900, "airQualityUnit": "counts", "airQualityWarmup": true, "dhtOk": true}"""));
        var warmup = await Poll(handler, DeviceRole.SensorNode);
        var warming = warmup.Readings.Single(item => item.Metric == "air_quality");
        Assert.Null(warming.Value);
        Assert.Equal("warming up", warming.Error);
        Assert.Equal(GetDataAdapter.FahrenheitToCelsius(68), warmup.Readings.Single(item => item.Metric == "temperature").Value);

        handler.Enqueue(_ => Text(HttpStatusCode.NotFound, ""));
        handler.Enqueue(_ => Text(HttpStatusCode.OK, """{"temperature": null, "humidity": null, "airQuality": 300, "airQualityUnit": "counts", "airQualityWarmup": false, "dhtOk": false}"""));
        var failed = await Poll(handler, DeviceRole.Combined);
        Assert.Null(failed.Readings.Single(item => item.Metric == "temperature").Value);
        Assert.Equal("dht read failed", failed.Readings.Single(item => item.Metric == "humidity").Error);
        Assert.Equal(300, failed.Readings.Single(item => item.Metric == "air_quality").Value);
    }

    [Fact]
    public async Task ApiSensorsStayUnchangedWhenStatusExists()
    {
        var handler = new ScriptHandler();
        handler.Enqueue(_ => Text(HttpStatusCode.OK, """{"firmware":"sensor-0.3.0-air-quality","mac":"AA:BB:CC:DD:EE:01","uptimeSec":12,"rssi":-40,"ip":"192.168.1.21"}"""));
        handler.Enqueue(_ => Text(HttpStatusCode.OK, """{"readings":[{"metric":"temperature","value":22.5,"unit":"C"},{"metric":"humidity","value":48.2,"unit":"%"},{"metric":"air_quality","value":null,"unit":"counts","error":"warming up"}]}"""));
        var result = await Poll(handler, DeviceRole.SensorNode);

        Assert.Equal(["/api/status", "/api/sensors"], handler.Paths);
        Assert.Equal("sensor-0.3.0-air-quality", result.Firmware);
        Assert.Equal(22.5, result.Readings.Single(item => item.Metric == "temperature").Value);
        Assert.Equal(48.2, result.Readings.Single(item => item.Metric == "humidity").Value);
        var air = result.Readings.Single(item => item.Metric == "air_quality");
        Assert.Null(air.Value);
        Assert.Equal("warming up", air.Error);
        Assert.Equal("counts", air.Unit);
    }

    [Fact]
    public async Task Relay404DoesNotCallGetData()
    {
        var handler = new ScriptHandler();
        handler.Enqueue(_ => Text(HttpStatusCode.NotFound, ""));
        var result = await Poll(handler, DeviceRole.RelayNode);
        Assert.False(result.Success);
        Assert.Equal(["/api/status"], handler.Paths);
    }

    [Theory]
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    [InlineData(HttpStatusCode.NotImplemented)]
    public async Task AbsentStatusRouteReadsGetData(HttpStatusCode status)
    {
        var handler = new ScriptHandler();
        handler.Enqueue(_ => Text(status, "no such route"));
        handler.Enqueue(_ => Text(HttpStatusCode.OK, ObservedGetData));
        var result = await Poll(handler, DeviceRole.Combined);
        Assert.True(result.Success);
        Assert.Equal(["/api/status", "/getdata"], handler.Paths);
        Assert.Equal(GetDataAdapter.FahrenheitToCelsius(74.7), result.Readings.Single(item => item.Metric == "temperature").Value);
    }

    [Fact]
    public async Task EmptyStatus500ReadsObservedGetData()
    {
        var handler = new ScriptHandler();
        handler.Enqueue(_ => Text(HttpStatusCode.InternalServerError, ""));
        handler.Enqueue(_ => Text(HttpStatusCode.OK, ObservedGetData));
        var result = await Poll(handler, DeviceRole.SensorNode);

        Assert.Equal(["/api/status", "/getdata"], handler.Paths);
        Assert.True(result.Success);
        var temperature = result.Readings.Single(item => item.Metric == "temperature");
        Assert.Equal(GetDataAdapter.FahrenheitToCelsius(74.7), temperature.Value);
        Assert.Equal("C", temperature.Unit);
        Assert.Null(temperature.Error);
        Assert.NotEqual(74.7, temperature.Value);
        var humidity = result.Readings.Single(item => item.Metric == "humidity");
        Assert.Equal(29.5, humidity.Value);
        Assert.Equal("%", humidity.Unit);
        Assert.Null(humidity.Error);
        var air = result.Readings.Single(item => item.Metric == "air_quality");
        Assert.Equal(16, air.Value);
        Assert.Equal("counts", air.Unit);
        Assert.Null(air.Error);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, """{"firmware":"sensor-0.3.0"}""")]
    [InlineData(HttpStatusCode.Unauthorized, "")]
    [InlineData(HttpStatusCode.Forbidden, "")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "")]
    [InlineData(HttpStatusCode.BadGateway, "")]
    public async Task LiveOrTransientStatusDoesNotReadGetData(HttpStatusCode status, string body)
    {
        var handler = new ScriptHandler();
        handler.Enqueue(_ => Text(status, body));
        var result = await Poll(handler, DeviceRole.SensorNode);
        Assert.False(result.Success);
        Assert.Equal(["/api/status"], handler.Paths);
    }

    [Fact]
    public async Task RelayEmpty500DoesNotCallGetData()
    {
        var handler = new ScriptHandler();
        handler.Enqueue(_ => Text(HttpStatusCode.InternalServerError, ""));
        var result = await Poll(handler, DeviceRole.RelayNode);
        Assert.False(result.Success);
        Assert.Equal(["/api/status"], handler.Paths);
    }

    [Fact]
    public async Task ConnectionFailureDoesNotCallGetData()
    {
        var handler = new ScriptHandler();
        handler.Enqueue(_ => throw new HttpRequestException("No route to host."));
        var result = await Poll(handler, DeviceRole.SensorNode);
        Assert.False(result.Success);
        Assert.Equal(["/api/status"], handler.Paths);
    }

    [Fact]
    public async Task RelativeHostFailsThatDeviceOnly()
    {
        using var http = new HttpClient(new ScriptHandler(), disposeHandler: false);
        var result = await new Esp8266Client(http).PollAsync(
            new DeviceEndpoint(Guid.NewGuid(), DeviceRole.SensorNode, "192.168.1.189", "board-key"),
            CancellationToken.None);
        Assert.False(result.Success);
    }

    private const string ObservedGetData = """{"temperature": 74.7, "humidity": 29.5, "airQuality": 16, "airQualityUnit": "counts", "airQualityWarmup": false, "dhtOk": true}""";

    private static async Task<DevicePollResult> Poll(ScriptHandler handler, DeviceRole role)
    {
        using var http = new HttpClient(handler, disposeHandler: false);
        var client = new Esp8266Client(http);
        return await client.PollAsync(new DeviceEndpoint(Guid.NewGuid(), role, "http://10.1.1.50/", "board-key"), CancellationToken.None);
    }

    private static HttpResponseMessage Text(HttpStatusCode status, string body)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class ScriptHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _responses = new();
        public List<string> Paths { get; } = [];
        public List<string> Keys { get; } = [];

        public void Enqueue(Func<HttpRequestMessage, HttpResponseMessage> respond) => _responses.Enqueue(respond);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            Keys.Add(request.Headers.TryGetValues("X-Device-Key", out var values) ? values.Single() : "");
            return Task.FromResult(_responses.Dequeue()(request));
        }
    }
}

[Collection("api")]
public class AirQualityApiTests : IClassFixture<ApiFactory>
{
    private readonly HttpClient _client;

    public AirQualityApiTests(ApiFactory factory)
    {
        _client = factory.CreateClient();
        _client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
    }

    [Fact]
    public async Task PolledGetDataIsStoredInCelsiusAndCounts()
    {
        var before = await _client.GetFromJsonAsync<HistoryBody>("/api/history?metric=airQuality&bucket=raw");
        Assert.NotNull(before);
        Assert.Equal("airQuality", before!.Metric);
        Assert.False(before.SensorInstalled);
        Assert.Empty(before.Points);

        var registered = await _client.PostAsJsonAsync("/api/devices", new
        {
            name = "Tent Sensor",
            role = "sensor",
            host = "http://192.168.1.189",
            capabilities = new[] { "temperature", "humidity", "airQuality" }
        });
        var registeredBody = await registered.Content.ReadAsStringAsync();
        Assert.True(registered.StatusCode == HttpStatusCode.OK, registeredBody);
        var created = JsonSerializer.Deserialize<CreatedDeviceBody>(registeredBody, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(created);
        Assert.False(string.IsNullOrWhiteSpace(created!.DeviceKey));
        Assert.Equal("sensor", created.Device.Role);
        Assert.Equal("http://192.168.1.189", created.Device.Host);
        Assert.Equal("climate-02", created.Device.NodeId);
        Assert.Equal(["temperature", "humidity", "airQuality"], created.Device.Capabilities);
        foreach (var sensorId in new[] { "dht11-01", "dht11-rh-01", "mq135-01" })
        {
            var sensors = await _client.GetAsync($"/api/sensors/{created.Device.NodeId}/{sensorId}/calibrations");
            Assert.Equal(HttpStatusCode.OK, sensors.StatusCode);
        }

        var missing = await _client.PostAsJsonAsync("/api/devices", new { role = "sensor", host = "http://192.168.1.189" });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);

        var handler = new PollHandler("""{"temperature": 74.7, "humidity": 29.5, "airQuality": 16, "airQualityUnit": "counts", "airQualityWarmup": false, "dhtOk": true}""");
        using var http = new HttpClient(handler);
        var polled = await new Esp8266Client(http).PollAsync(
            new DeviceEndpoint(DemoIds.SensorDevice, DeviceRole.SensorNode, "http://10.1.1.50/", "board-key"),
            CancellationToken.None);
        await PostAsync(polled.Readings);

        var celsius = GetDataAdapter.FahrenheitToCelsius(74.7);
        var current = await _client.GetFromJsonAsync<List<ReadingBody>>("/api/readings/current") ?? [];
        var air = current.Single(item => item.Metric == "airQuality");
        Assert.Equal(16, air.Value);
        Assert.Equal("counts", air.Unit);
        Assert.Equal("valid", air.Quality);
        Assert.False(air.Derived);
        var temperature = current.Single(item => item.Metric == "temperature");
        Assert.Equal(celsius, temperature.Value!.Value, 3);
        Assert.Equal("C", temperature.Unit);
        Assert.Equal("valid", temperature.Quality);
        Assert.NotEqual(74.7, temperature.Value);
        var humidity = current.Single(item => item.Metric == "humidity");
        Assert.Equal(29.5, humidity.Value!.Value, 1);
        Assert.Equal("valid", humidity.Quality);
        Assert.DoesNotContain(current, item => item.Metric is "co2" or "vocIndex");

        var dashboard = await _client.GetFromJsonAsync<DashboardBody>("/api/dashboard") ?? throw new InvalidOperationException("Dashboard was empty.");
        Assert.Equal(
            ["temperature", "humidity", "vpd", "ph", "ec", "co2", "solutionTemperature", "reservoirLevel", "dissolvedOxygen", "dli"],
            dashboard.Metrics.Select(item => item.Metric));
        Assert.Equal(celsius, dashboard.Metrics.Single(item => item.Metric == "temperature").Value!.Value, 3);
        Assert.Equal(29.5, dashboard.Metrics.Single(item => item.Metric == "humidity").Value!.Value, 1);
        var co2Tile = dashboard.Metrics.Single(item => item.Metric == "co2");
        Assert.False(co2Tile.Installed);
        Assert.Null(co2Tile.Value);
        Assert.Equal(16, dashboard.Readings.Single(item => item.Metric == "airQuality").Value);
        Assert.Equal("counts", dashboard.Readings.Single(item => item.Metric == "airQuality").Unit);
        Assert.False(dashboard.Parameters.Single(item => item.Key == "co2_ppm").Active);
        Assert.Null(dashboard.Parameters.Single(item => item.Key == "co2_ppm").Value);
        Assert.False(dashboard.Parameters.Single(item => item.Key == "voc_index").Active);
        Assert.Null(dashboard.Parameters.Single(item => item.Key == "voc_index").Value);

        var history = await _client.GetFromJsonAsync<HistoryBody>("/api/history?metric=air_quality&bucket=raw");
        Assert.Equal("airQuality", history!.Metric);
        Assert.True(history.SensorInstalled);
        Assert.Equal(16, Assert.Single(history.Points).Value);
        var temperatures = await _client.GetFromJsonAsync<HistoryBody>("/api/history?metric=temperature&bucket=raw");
        var storedTemperature = Assert.Single(temperatures!.Points).Value;
        Assert.Equal(celsius, storedTemperature!.Value, 3);
        Assert.NotEqual(74.7, storedTemperature);
        var co2History = await _client.GetFromJsonAsync<HistoryBody>("/api/history?metric=co2&bucket=raw");
        Assert.False(co2History!.SensorInstalled);
        Assert.Empty(co2History.Points);

        await PostAsync([new WireReading("air_quality", null, "counts", "warming up")]);
        var afterWarmup = await _client.GetFromJsonAsync<HistoryBody>("/api/history?metric=airquality&bucket=raw");
        Assert.Equal(16, Assert.Single(afterWarmup!.Points).Value);
        var stillCurrent = await _client.GetFromJsonAsync<List<ReadingBody>>("/api/readings/current") ?? [];
        Assert.Equal(16, stillCurrent.Single(item => item.Metric == "airQuality").Value);

        await PostAsync(
        [
            new WireReading("temperature", null, null, "dht read failed"),
            new WireReading("humidity", null, null, "dht read failed"),
            new WireReading("air_quality", 420, "counts", null)
        ]);
        var afterFailure = await _client.GetFromJsonAsync<HistoryBody>("/api/history?metric=temperature&bucket=raw");
        Assert.Equal(celsius, Assert.Single(afterFailure!.Points).Value!.Value, 3);
        var airHistory = await _client.GetFromJsonAsync<HistoryBody>("/api/history?metric=airQuality&bucket=raw");
        Assert.Equal(new double?[] { 16, 420 }, airHistory!.Points.Select(point => point.Value).ToArray());
        var latest = await _client.GetFromJsonAsync<List<ReadingBody>>("/api/readings/current") ?? [];
        Assert.Equal(celsius, latest.Single(item => item.Metric == "temperature").Value!.Value, 3);
        Assert.Equal(420, latest.Single(item => item.Metric == "airQuality").Value);
        Assert.Equal("counts", latest.Single(item => item.Metric == "airQuality").Unit);

        await PostAsync([new WireReading("air_quality", 400, null, null)]);
        await Task.Delay(20);
        await PostAsync([new WireReading("air_quality", 410, "ppm", null)]);
        var normalized = await _client.GetFromJsonAsync<List<ReadingBody>>("/api/readings/current") ?? [];
        Assert.Equal(410, normalized.Single(item => item.Metric == "airQuality").Value);
        Assert.Equal("counts", normalized.Single(item => item.Metric == "airQuality").Unit);
        var co2Still = await _client.GetFromJsonAsync<HistoryBody>("/api/history?metric=co2&bucket=raw");
        Assert.Empty(co2Still!.Points);
    }

    private async Task PostAsync(IReadOnlyList<WireReading> readings)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/devices/{DemoIds.SensorDevice}/readings")
        {
            Content = JsonContent.Create(new
            {
                readings = readings.Select(item => new { metric = item.Metric, value = item.Value, unit = item.Unit, error = item.Error }).ToArray()
            })
        };
        request.Headers.Add("X-Device-Key", "sim-sensor-key");
        var response = await _client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.NoContent, body);
    }

    private sealed class PollHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/getdata")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private sealed class HistoryBody
    {
        public string Metric { get; set; } = "";
        public bool SensorInstalled { get; set; }
        public List<PointBody> Points { get; set; } = [];
    }

    private sealed class PointBody
    {
        public double? Value { get; set; }
    }

    private sealed class ReadingBody
    {
        public string Metric { get; set; } = "";
        public double? Value { get; set; }
        public string Unit { get; set; } = "";
        public string Quality { get; set; } = "";
        public bool Derived { get; set; }
    }

    private sealed class DashboardBody
    {
        public List<MetricBody> Metrics { get; set; } = [];
        public List<ReadingBody> Readings { get; set; } = [];
        public List<ParameterBody> Parameters { get; set; } = [];
    }

    private sealed class MetricBody
    {
        public string Metric { get; set; } = "";
        public bool Installed { get; set; }
        public double? Value { get; set; }
    }

    private sealed class ParameterBody
    {
        public string Key { get; set; } = "";
        public bool Active { get; set; }
        public double? Value { get; set; }
    }

    private sealed class CreatedDeviceBody
    {
        public DeviceBody Device { get; set; } = new();
        public string DeviceKey { get; set; } = "";
    }

    private sealed class DeviceBody
    {
        public string Role { get; set; } = "";
        public string? NodeId { get; set; }
        public string Host { get; set; } = "";
        public List<string> Capabilities { get; set; } = [];
    }
}

public class DeviceStatusRetryTests
{
    [Fact]
    public async Task EmptyStatus500IsNotRetriedBeforeGetData()
    {
        var handler = new CountingHandler();
        var services = new ServiceCollection();
        services.AddLogging();
        var database = Path.Combine(Path.GetTempPath(), $"hydro-retry-{Guid.NewGuid():N}.db");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Hydrotronics"] = $"Data Source={database}",
            ["Hydrotronics:Mode"] = "Hardware",
            ["Hydrotronics:LoopEnabled"] = "false",
            ["Hydrotronics:HttpTimeoutSeconds"] = "3",
            ["HostMetrics:Source"] = "Push"
        }).Build();
        services.AddHydrotronics(configuration, Path.GetTempPath());
        services.Configure<HttpClientFactoryOptions>(typeof(IDeviceGateway).Name, options =>
        {
            options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = handler);
        });

        await using var provider = services.BuildServiceProvider();
        var gateway = provider.GetRequiredService<IDeviceGateway>();
        var result = await gateway.PollAsync(
            new DeviceEndpoint(Guid.NewGuid(), DeviceRole.SensorNode, "http://192.168.1.189/", "board-key"),
            CancellationToken.None);

        Assert.Equal(1, handler.Count("/api/status"));
        Assert.Equal(1, handler.Count("/getdata"));
        Assert.True(result.Success);
        Assert.Equal(GetDataAdapter.FahrenheitToCelsius(74.7), result.Readings.Single(item => item.Metric == "temperature").Value);
        Assert.Equal(29.5, result.Readings.Single(item => item.Metric == "humidity").Value);
        Assert.Equal(16, result.Readings.Single(item => item.Metric == "air_quality").Value);
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var candidate = database + suffix;
            if (File.Exists(candidate))
            {
                File.Delete(candidate);
            }
        }
    }

    private sealed class CountingHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);

        public int Count(string path) => _counts.TryGetValue(path, out var count) ? count : 0;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            _counts[path] = Count(path) + 1;
            if (path == "/getdata")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"temperature": 74.7, "humidity": 29.5, "airQuality": 16, "airQualityUnit": "counts", "airQualityWarmup": false, "dhtOk": true}""",
                        Encoding.UTF8,
                        "application/json")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent("", Encoding.UTF8, "application/json")
            });
        }
    }
}
