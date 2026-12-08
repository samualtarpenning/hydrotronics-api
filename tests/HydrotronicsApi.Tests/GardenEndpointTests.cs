using System.Net;
using System.Text;
using System.Text.Json;

namespace HydrotronicsApi.Tests;

public sealed class GardenEndpointTests : IClassFixture<GardenApiFactory>
{
    private readonly GardenApiFactory _factory;

    public GardenEndpointTests(GardenApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Get_garden_then_toggle_the_pump()
    {
        using var client = _factory.CreateClient();

        var json = await ReadOk(await client.GetAsync("/garden"));
        var levels = json.GetProperty("levels");
        Assert.Equal(4, levels.GetArrayLength());
        Assert.Equal("crown", levels[0].GetProperty("id").GetString());
        Assert.Equal("Crown", levels[0].GetProperty("name").GetString());
        Assert.Equal(4, levels[0].GetProperty("tier").GetInt32());
        Assert.Equal(78, levels[0].GetProperty("moisture").GetDouble());
        Assert.False(levels[0].GetProperty("lightOn").GetBoolean());
        Assert.False(levels[0].GetProperty("watering").GetBoolean());
        Assert.Equal(JsonValueKind.String, levels[0].GetProperty("lastWatered").ValueKind);

        Assert.Equal("upper", levels[1].GetProperty("id").GetString());
        Assert.Equal("Upper", levels[1].GetProperty("name").GetString());
        Assert.Equal("mid", levels[2].GetProperty("id").GetString());
        Assert.Equal("Mid", levels[2].GetProperty("name").GetString());
        Assert.True(levels[2].GetProperty("lightOn").GetBoolean());
        Assert.Equal(48, levels[2].GetProperty("moisture").GetDouble());
        Assert.Equal("base", levels[3].GetProperty("id").GetString());
        Assert.Equal("Base", levels[3].GetProperty("name").GetString());
        Assert.Equal(1, levels[3].GetProperty("tier").GetInt32());
        Assert.Equal(27, levels[3].GetProperty("moisture").GetDouble());

        var nodes = json.GetProperty("nodes");
        Assert.Equal(3, nodes.GetArrayLength());
        Assert.Equal("tower", nodes[0].GetProperty("id").GetString());
        Assert.Equal("Tower sensors", nodes[0].GetProperty("name").GetString());
        Assert.True(nodes[0].GetProperty("online").GetBoolean());
        Assert.Equal("4 probes reporting", nodes[0].GetProperty("status").GetString());
        Assert.Equal("reservoir", nodes[1].GetProperty("id").GetString());
        Assert.Equal("Reservoir and pump", nodes[1].GetProperty("name").GetString());
        Assert.Equal("Pump is off", nodes[1].GetProperty("status").GetString());
        Assert.Equal("lights", nodes[2].GetProperty("id").GetString());
        Assert.Equal("Lights", nodes[2].GetProperty("name").GetString());
        Assert.Equal("1 of 4 lights on", nodes[2].GetProperty("status").GetString());

        var reservoir = json.GetProperty("reservoir");
        Assert.Equal(64, reservoir.GetProperty("levelPercent").GetDouble());
        Assert.Equal(18, reservoir.GetProperty("capacityLiters").GetDouble());
        Assert.False(reservoir.GetProperty("pumpOn").GetBoolean());
        Assert.Equal(JsonValueKind.Null, reservoir.GetProperty("pumpTargetName").ValueKind);
        Assert.Equal(JsonValueKind.String, json.GetProperty("observedAt").ValueKind);

        var watering = await ReadOk(await client.PostAsync("/garden/levels/base/water", null));
        Assert.True(watering.GetProperty("reservoir").GetProperty("pumpOn").GetBoolean());
        Assert.Equal("Base", watering.GetProperty("reservoir").GetProperty("pumpTargetName").GetString());
        Assert.True(watering.GetProperty("levels")[3].GetProperty("watering").GetBoolean());
        Assert.False(watering.GetProperty("levels")[0].GetProperty("watering").GetBoolean());
        Assert.Equal("Pump feeding Base", watering.GetProperty("nodes")[1].GetProperty("status").GetString());

        var stopped = await ReadOk(await client.PostAsync("/garden/pump/stop", null));
        Assert.False(stopped.GetProperty("reservoir").GetProperty("pumpOn").GetBoolean());
        Assert.Equal(JsonValueKind.Null, stopped.GetProperty("reservoir").GetProperty("pumpTargetName").ValueKind);
        Assert.False(stopped.GetProperty("levels")[3].GetProperty("watering").GetBoolean());
        Assert.Equal("Pump is off", stopped.GetProperty("nodes")[1].GetProperty("status").GetString());

        var missing = await client.PostAsync("/garden/levels/nope/water", null);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        using var lightBody = new StringContent("""{"on":false}""", Encoding.UTF8, "application/json");
        var lit = await ReadOk(await client.PostAsync("/garden/levels/mid/light", lightBody));
        Assert.False(lit.GetProperty("levels")[2].GetProperty("lightOn").GetBoolean());
        Assert.Equal("All lights off", lit.GetProperty("nodes")[2].GetProperty("status").GetString());

        Assert.True(File.Exists(_factory.DatabasePath));
    }

    private static async Task<JsonElement> ReadOk(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.IsSuccessStatusCode,
            $"{(int)response.StatusCode} {response.StatusCode}: {body}");
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.Clone();
    }
}

public sealed class MqttDownTests : IClassFixture<MqttDownFactory>
{
    private readonly MqttDownFactory _factory;

    public MqttDownTests(MqttDownFactory factory) => _factory = factory;

    [Fact]
    public async Task Garden_is_served_when_the_broker_is_down()
    {
        using var client = _factory.CreateClient();
        var response = await client.GetAsync("/garden");
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal("Crown", doc.RootElement.GetProperty("levels")[0].GetProperty("name").GetString());
        Assert.False(doc.RootElement.GetProperty("reservoir").GetProperty("pumpOn").GetBoolean());
    }
}
