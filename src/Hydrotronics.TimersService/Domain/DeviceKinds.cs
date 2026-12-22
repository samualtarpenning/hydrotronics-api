using Hydrotronics.TimersService.Exceptions;

namespace Hydrotronics.TimersService.Domain;

public static class DeviceKinds
{
    public const string Lights = "lights";
    public const string Pump = "pump";
    public const string Fan = "fan";
    public const string Exhaust = "exhaust";

    public static readonly Guid LightsActuatorId = Guid.Parse("55555555-5555-4555-8555-555555555555");
    public static readonly Guid PumpActuatorId = Guid.Parse("66666666-6666-4666-8666-666666666666");
    public static readonly Guid FanActuatorId = Guid.Parse("77777777-7777-4777-8777-777777777777");
    public static readonly Guid ExhaustActuatorId = Guid.Parse("88888888-8888-4888-8888-888888888888");

    public static readonly string[] All = [Lights, Pump, Fan, Exhaust];

    public static string Normalize(string? value)
    {
        var kind = (value ?? "").Trim().ToLowerInvariant();
        return kind switch
        {
            "lights" or "light" => Lights,
            "pump" => Pump,
            "fan" => Fan,
            "exhaust" => Exhaust,
            _ => throw new TimersValidationException("deviceKind must be lights, pump, fan, or exhaust.")
        };
    }

    public static Guid DefaultActuatorId(string deviceKind) => Normalize(deviceKind) switch
    {
        Lights => LightsActuatorId,
        Pump => PumpActuatorId,
        Fan => FanActuatorId,
        _ => ExhaustActuatorId
    };

    public static string FromActuatorId(Guid actuatorId)
    {
        if (actuatorId == LightsActuatorId)
        {
            return Lights;
        }

        if (actuatorId == PumpActuatorId)
        {
            return Pump;
        }

        if (actuatorId == FanActuatorId)
        {
            return Fan;
        }

        if (actuatorId == ExhaustActuatorId)
        {
            return Exhaust;
        }

        throw new TimersValidationException("actuatorId is not one of the four mapped devices.");
    }
}
