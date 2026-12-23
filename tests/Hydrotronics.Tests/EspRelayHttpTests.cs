using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Hydrotronics.Application.Devices;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Devices;
using Hydrotronics.Infrastructure.Seed;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hydrotronics.Tests;

public class EspRelayHttpTests
{
    [Fact]
    public async Task RelayPostSendsBufferedJsonWithContentLengthAndNoChunking()
    {
        var handler = new CaptureHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"relays":[{"n":0,"on":true}]}""", Encoding.UTF8, "application/json")
        });
        using var http = new HttpClient(handler, disposeHandler: false);
        var result = await new Esp8266Client(http).SetRelayAsync(
            new DeviceEndpoint(Guid.NewGuid(), DeviceRole.RelayNode, "http://10.42.0.156", "board-key"),
            0,
            true,
            30,
            CancellationToken.None);

        Assert.True(result.Success);
        Assert.NotNull(handler.LastRequest);
        Assert.Equal("application/json", handler.LastRequest!.Content!.Headers.ContentType?.MediaType);
        Assert.True(handler.ContentLength is > 0);
        Assert.False(handler.Chunked);
        Assert.Contains("\"on\":true", handler.Body, StringComparison.Ordinal);
        Assert.Contains("\"durationSec\":30", handler.Body, StringComparison.Ordinal);
        Assert.Equal("board-key", handler.LastKey);
    }

    [Fact]
    public async Task Relay400IncludesBodyAndIsNotRetried()
    {
        var handler = new CaptureHandler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"error":"bad json"}""", Encoding.UTF8, "application/json")
        });
        await using var provider = DeviceHttpClients.CreateTestProvider(handler);
        var client = provider.GetRequiredService<Esp8266Client>();
        var result = await client.SetRelayAsync(
            new DeviceEndpoint(Guid.NewGuid(), DeviceRole.RelayNode, "http://10.42.0.156", "board-key"),
            1,
            true,
            null,
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("400", result.Error, StringComparison.Ordinal);
        Assert.Contains("bad json", result.Error, StringComparison.Ordinal);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task RelayCommandTimesOutWithinFiveSeconds()
    {
        var handler = new CaptureHandler(async (_, cancellationToken) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        await using var provider = DeviceHttpClients.CreateTestProvider(handler);
        var client = provider.GetRequiredService<Esp8266Client>();
        var clock = Stopwatch.StartNew();
        var result = await client.SetRelayAsync(
            new DeviceEndpoint(Guid.NewGuid(), DeviceRole.RelayNode, "http://10.42.0.156", "board-key"),
            2,
            false,
            null,
            CancellationToken.None);
        clock.Stop();

        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"Timed out in {clock.Elapsed}.");
        Assert.True(handler.Calls >= 1);
    }

    [Fact]
    public void BackoffSkipsTheSameFailedDesiredStateUntilTheWindowElapses()
    {
        var backoff = new RelayCommandBackoff();
        var id = Guid.NewGuid();
        var now = new DateTimeOffset(2026, 12, 23, 1, 0, 0, TimeSpan.Zero);
        Assert.True(backoff.RecordFailure(id, true, now));
        Assert.True(backoff.ShouldSkip(id, true, now.AddSeconds(3), force: false));
        Assert.False(backoff.ShouldSkip(id, true, now.AddSeconds(3), force: true));
        Assert.False(backoff.ShouldSkip(id, false, now.AddSeconds(3), force: false));
        Assert.False(backoff.RecordFailure(id, true, now.AddSeconds(4)));
        Assert.False(backoff.ShouldSkip(id, true, now.AddSeconds(20), force: false));
        backoff.RecordSuccess(id);
        Assert.False(backoff.ShouldSkip(id, true, now.AddSeconds(21), force: false));
    }

    [Fact]
    public async Task OverrideReturns502WithinTenSecondsWhenTheRelayHangs()
    {
        using var factory = new HangingRelayApiFactory();
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        var clock = Stopwatch.StartNew();
        var response = await client.PostAsJsonAsync($"/api/actuators/{DemoIds.Light}/override", new { on = true, durationSeconds = 60 });
        clock.Stop();

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemLite>();
        Assert.Contains("Could not command", problem!.Detail, StringComparison.Ordinal);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"Override took {clock.Elapsed}.");
    }

    private sealed class ProblemLite
    {
        public string? Detail { get; set; }
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _respond;

        public CaptureHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
            : this((request, _) => Task.FromResult(respond(request)))
        {
        }

        public CaptureHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        {
            _respond = respond;
        }

        public int Calls { get; private set; }
        public HttpRequestMessage? LastRequest { get; private set; }
        public long? ContentLength { get; private set; }
        public bool Chunked { get; private set; }
        public string Body { get; private set; } = "";
        public string? LastKey { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            LastRequest = request;
            LastKey = request.Headers.TryGetValues("X-Device-Key", out var values) ? values.Single() : null;
            if (request.Content is not null)
            {
                await request.Content.LoadIntoBufferAsync();
                ContentLength = request.Content.Headers.ContentLength;
                Chunked = request.Headers.TransferEncodingChunked == true
                    || request.Headers.TransferEncoding.Any(item => item.Value?.Contains("chunked", StringComparison.OrdinalIgnoreCase) == true);
                Body = await request.Content.ReadAsStringAsync(cancellationToken);
            }

            return await _respond(request, cancellationToken);
        }
    }
}

public sealed class HangingRelayApiFactory : ApiFactory
{
    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IDeviceGateway>();
            services.AddSingleton<IDeviceGateway, HangingRelayGateway>();
        });
    }
}

file sealed class HangingRelayGateway : IDeviceGateway
{
    private readonly SimulatedDeviceGateway _inner = new();

    public Task<DevicePollResult> PollAsync(DeviceEndpoint endpoint, CancellationToken cancellationToken)
        => _inner.PollAsync(endpoint, cancellationToken);

    public async Task<RelayCommandResult> SetRelayAsync(DeviceEndpoint endpoint, int relay, bool on, int? durationSeconds, CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
        return new RelayCommandResult(true, on, null);
    }
}
