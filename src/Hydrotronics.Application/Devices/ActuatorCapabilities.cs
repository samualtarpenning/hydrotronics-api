using Hydrotronics.Domain;

namespace Hydrotronics.Application.Devices;

public static class ActuatorCapabilities
{
    public static bool TryParse(string? capability, out ActuatorKind kind)
    {
        switch (capability?.Trim().ToLowerInvariant())
        {
            case "light" or "lights":
                kind = ActuatorKind.Light;
                return true;
            case "pump" or "pumps":
                kind = ActuatorKind.Pump;
                return true;
            case "fan" or "fans":
                kind = ActuatorKind.Fan;
                return true;
            case "exhaust":
                kind = ActuatorKind.Exhaust;
                return true;
            default:
                kind = default;
                return false;
        }
    }

    /// <summary>
    /// relay-0.2.0 channels are fixed: 0 lights, 1 pump, 2 fan, 3 exhaust.
    /// </summary>
    public static int RelayIndex(ActuatorKind kind) => kind switch
    {
        ActuatorKind.Light => 0,
        ActuatorKind.Pump => 1,
        ActuatorKind.Fan => 2,
        ActuatorKind.Exhaust => 3,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown actuator kind.")
    };

    public static bool IncludesRelayCapability(IEnumerable<string>? capabilities)
        => capabilities?.Any(item => TryParse(item, out _)) == true;

    public static bool IncludesLight(IEnumerable<string>? capabilities)
        => capabilities?.Any(item => TryParse(item, out var kind) && kind == ActuatorKind.Light) == true;

    public static string DefaultName(ActuatorKind kind) => kind switch
    {
        ActuatorKind.Light => "Lights",
        ActuatorKind.Pump => "Irrigation pump",
        ActuatorKind.Fan => "Circulation fan",
        ActuatorKind.Exhaust => "Exhaust fan",
        _ => kind.ToString()
    };
}
