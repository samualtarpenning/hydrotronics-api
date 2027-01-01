using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
namespace Hydrotronics.Tests;

[Collection("api")]
public class ReportsRecordsTests
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    [Fact]
    public async Task StageHistorySeedsCurrentStageAndPostClosesTheOpenRow()
    {
        using var factory = new ApiFactory();
        var client = Authed(factory);
        var seeded = await client.GetFromJsonAsync<PageBody<StageBody>>("/api/stages/history", Json);
        Assert.NotNull(seeded);
        Assert.Contains(seeded!.Items, item => item.Stage == "vegetative" && item.EndedAt is null);

        var opened = await client.PostAsJsonAsync("/api/stages", new { stage = "flowering", startedAt = DateTimeOffset.UtcNow, note = "buds" });
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        var row = await opened.Content.ReadFromJsonAsync<StageBody>(Json);
        Assert.Equal("flowering", row!.Stage);
        Assert.Null(row.EndedAt);

        var history = await client.GetFromJsonAsync<PageBody<StageBody>>("/api/stages/history", Json);
        Assert.Contains(history!.Items, item => item.Stage == "vegetative" && item.EndedAt is not null);
        Assert.Contains(history.Items, item => item.Stage == "flowering" && item.EndedAt is null);

        var active = await client.GetFromJsonAsync<ActiveBody>("/api/stages/active", Json);
        Assert.Equal("flowering", active!.StageKey);

        var bad = await client.PostAsJsonAsync("/api/stages", new { stage = "harvest" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task ActiveStagePutAlsoRecordsHistory()
    {
        using var factory = new ApiFactory();
        var client = Authed(factory);
        var changed = await client.PutAsJsonAsync("/api/stages/active", new { stageKey = "fruiting" });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var history = await client.GetFromJsonAsync<PageBody<StageBody>>("/api/stages/history", Json);
        Assert.Contains(history!.Items, item => item.Stage == "fruiting" && item.EndedAt is null);
    }

    [Fact]
    public async Task DosingRecordsValidateAndPage()
    {
        using var factory = new ApiFactory();
        var client = Authed(factory);
        var created = await client.PostAsJsonAsync("/api/dosing/records", new { kind = "phDown", amountMl = 2.5, note = "manual", phBefore = 6.2, phAfter = 5.9 });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var row = await created.Content.ReadFromJsonAsync<DoseBody>(Json);
        Assert.Equal("phDown", row!.Kind);
        Assert.Equal("manual", row.Source);
        Assert.Equal(2.5, row.AmountMl);

        var page = await client.GetFromJsonAsync<PageBody<DoseBody>>("/api/dosing/records?kind=phDown&pageSize=1", Json);
        Assert.Single(page!.Items);
        Assert.True(page.Total >= 1);

        var unknown = await client.GetFromJsonAsync<PageBody<DoseBody>>("/api/dosing/records?kind=calMag", Json);
        Assert.Empty(unknown!.Items);

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/dosing/records", new { kind = "phUp", amountMl = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/dosing/records", new { kind = "phUp", amountMl = 1, phBefore = 15 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/dosing/records?from=2020-01-01T00:00:00Z&to=2027-01-01T00:00:00Z")).StatusCode);

        var caps = await client.GetFromJsonAsync<CapabilitiesBody>("/api/capabilities", Json);
        Assert.True(caps!.Sources.Single(item => item.Id == "dosing").Count24h >= 1);
        Assert.True(caps.Sources.Single(item => item.Id == "stages").Count24h >= 1);
    }

    [Fact]
    public async Task HarvestsRequireWeightAndSupportUpdateDelete()
    {
        using var factory = new ApiFactory();
        var client = Authed(factory);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/harvests", new { date = "2027-01-01", count = 4 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/harvests", new { date = "2027-01-01", weightGrams = -1 })).StatusCode);

        var created = await client.PostAsJsonAsync("/api/harvests", new { date = "2027-01-01", weightGrams = 120.5, count = 8, grade = "A", note = "first" });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var row = await created.Content.ReadFromJsonAsync<HarvestBody>(Json);
        Assert.Equal("2027-01-01", row!.Date);
        Assert.Equal(120.5, row.WeightGrams);
        Assert.Equal("A", row.Grade);

        var updated = await client.PutAsJsonAsync($"/api/harvests/{row.Id}", new { date = "2027-01-01", weightGrams = 130, count = 8, grade = "B" });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var after = await updated.Content.ReadFromJsonAsync<HarvestBody>(Json);
        Assert.Equal(130, after!.WeightGrams);
        Assert.Equal("B", after.Grade);

        var list = await client.GetFromJsonAsync<PageBody<HarvestBody>>("/api/harvests?from=2026-12-31T00:00:00Z&to=2027-01-02T00:00:00Z", Json);
        Assert.Contains(list!.Items, item => item.Id == row.Id);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/harvests/{row.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/harvests/{row.Id}")).StatusCode);
    }

    private sealed class CapabilitiesBody
    {
        public List<SourceBody> Sources { get; set; } = [];
    }

    private sealed class SourceBody
    {
        public string Id { get; set; } = "";
        public int Count24h { get; set; }
    }

    private static HttpClient Authed(ApiFactory factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        return client;
    }

    private sealed class PageBody<T>
    {
        public List<T> Items { get; set; } = [];
        public int Total { get; set; }
    }

    private sealed class StageBody
    {
        public string Stage { get; set; } = "";
        public DateTimeOffset? EndedAt { get; set; }
    }

    private sealed class ActiveBody
    {
        public string StageKey { get; set; } = "";
    }

    private sealed class DoseBody
    {
        public string Kind { get; set; } = "";
        public double AmountMl { get; set; }
        public string Source { get; set; } = "";
    }

    private sealed class HarvestBody
    {
        public long Id { get; set; }
        public string Date { get; set; } = "";
        public double WeightGrams { get; set; }
        public string? Grade { get; set; }
    }
}
