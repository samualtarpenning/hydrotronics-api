using HydrotronicsApi.Mqtt;

namespace HydrotronicsApi.Tests;

public sealed class MqttMessageTests
{
    [Fact]
    public void Commands_use_the_garden_topics()
    {
        var pump = MqttMessages.PumpCommand("hydrotronics", "base");
        Assert.Equal("hydrotronics/reservoir/pump/set", pump.Topic);
        Assert.Equal("""{"on":true,"levelId":"base"}""", pump.Payload);

        var stop = MqttMessages.PumpCommand("hydrotronics", null);
        Assert.Equal("""{"on":false,"levelId":null}""", stop.Payload);

        var light = MqttMessages.LightCommand("hydrotronics", "mid", false);
        Assert.Equal("hydrotronics/lights/mid/set", light.Topic);
        Assert.Equal("""{"on":false}""", light.Payload);
    }

    [Fact]
    public void Tower_moisture_accepts_a_map_or_one_pocket()
    {
        var map = MqttMessages.Parse(
            "hydrotronics/tower/moisture",
            """{"crown":70,"upper":60,"mid":50,"base":40}""",
            "hydrotronics");
        Assert.Equal("tower", map.NodeId);
        Assert.Equal(70, map.Moisture!["crown"]);
        Assert.Equal(40, map.Moisture["base"]);

        var one = MqttMessages.Parse("hydrotronics/tower/base/moisture", "27.5", "hydrotronics");
        Assert.Equal(27.5, one.Moisture!["base"]);
    }

    [Fact]
    public void Reservoir_level_and_heartbeats_mark_the_right_node()
    {
        var level = MqttMessages.Parse(
            "hydrotronics/reservoir/level",
            """{"levelPercent":41.5}""",
            "hydrotronics");
        Assert.Equal("reservoir", level.NodeId);
        Assert.Equal(41.5, level.ReservoirPercent);

        var plain = MqttMessages.Parse("hydrotronics/reservoir/level", "62", "hydrotronics");
        Assert.Equal(62, plain.ReservoirPercent);

        var beat = MqttMessages.Parse("hydrotronics/lights/heartbeat", "1", "hydrotronics");
        Assert.Equal("lights", beat.NodeId);
        Assert.Null(beat.Lights);
        Assert.Null(beat.Moisture);
    }

    [Fact]
    public void Light_state_and_bad_payloads_do_not_throw()
    {
        var lights = MqttMessages.Parse(
            "hydrotronics/lights/state",
            """{"crown":false,"mid":true}""",
            "hydrotronics");
        Assert.False(lights.Lights!["crown"]);
        Assert.True(lights.Lights["mid"]);

        var one = MqttMessages.Parse("hydrotronics/lights/upper/state", """{"on":true}""", "hydrotronics");
        Assert.True(one.Lights!["upper"]);

        var broken = MqttMessages.Parse("hydrotronics/tower/moisture", "{", "hydrotronics");
        Assert.Equal("tower", broken.NodeId);
        Assert.Null(broken.Moisture);

        var ignored = MqttMessages.Parse("hydrotronics/reservoir/pump/set", """{"on":true}""", "hydrotronics");
        Assert.Null(ignored.NodeId);

        var other = MqttMessages.Parse("other/topic", "1", "hydrotronics");
        Assert.Null(other.NodeId);
    }
}
