namespace HydrotronicsApi.Mqtt;

public sealed class MqttOptions
{
    public const string Section = "Mqtt";

    public bool Enabled { get; set; } = true;

    public string Host { get; set; } = "localhost";

    public int Port { get; set; } = 1883;

    public string ClientId { get; set; } = "hydrotronics-api";

    public string TopicPrefix { get; set; } = "hydrotronics";
}
