using Hydrotronics.TimersService.Exceptions;

namespace Hydrotronics.TimersService.Domain;

public static class TimerModes
{
    public const string Window = "Window";
    public const string Interval = "Interval";

    public static string Normalize(string? value)
    {
        var mode = (value ?? "").Trim();
        if (mode.Equals(Window, StringComparison.OrdinalIgnoreCase))
        {
            return Window;
        }

        if (mode.Equals(Interval, StringComparison.OrdinalIgnoreCase))
        {
            return Interval;
        }

        throw new TimersValidationException("mode must be Window or Interval.");
    }
}
