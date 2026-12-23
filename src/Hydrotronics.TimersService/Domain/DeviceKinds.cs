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
        if (TryFromActuatorId(actuatorId, out var kind))
        {
            return kind;
        }

        throw new TimersValidationException("actuatorId is not one of the four mapped devices.");
    }

    public static bool TryFromActuatorId(Guid actuatorId, out string deviceKind)
    {
        if (actuatorId == LightsActuatorId)
        {
            deviceKind = Lights;
            return true;
        }

        if (actuatorId == PumpActuatorId)
        {
            deviceKind = Pump;
            return true;
        }

        if (actuatorId == FanActuatorId)
        {
            deviceKind = Fan;
            return true;
        }

        if (actuatorId == ExhaustActuatorId)
        {
            deviceKind = Exhaust;
            return true;
        }

        deviceKind = "";
        return false;
    }

    public static string KindFromActuatorKindName(string? kind) => (kind ?? "").Trim().ToLowerInvariant() switch
    {
        "light" or "lights" => Lights,
        "pump" => Pump,
        "fan" => Fan,
        "exhaust" => Exhaust,
        _ => Normalize(kind)
    };
}
