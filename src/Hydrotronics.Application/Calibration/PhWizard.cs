using Hydrotronics.Application.Contracts;

namespace Hydrotronics.Application.Calibration;

public static class PhWizard
{
    public static readonly string[] Kinds = ["prepare", "mid", "low", "high", "finish"];

    public static PhWizardDto Describe() => new()
    {
        Metric = "ph",
        TemperatureCompensated = false,
        Note = "Atlas EZO order. The 7.00 mid point clears any prior calibration. pH is not temperature-compensated because no solution temperature sensor is installed. Capturing a point only logs a calibration record; this server does not send a probe command.",
        Steps =
        [
            Step(1, "prepare", "Prepare", null, true, false),
            Step(2, "mid", "Mid 7.00", 7.00, true, true),
            Step(3, "low", "Low 4.00", 4.00, true, false),
            Step(4, "high", "High 10.00", 10.00, false, false),
            Step(5, "finish", "Finish", null, true, false)
        ]
    };

    public static string NameOf(string kind) => kind switch
    {
        "prepare" => "Prepare",
        "mid" => "Mid 7.00",
        "low" => "Low 4.00",
        "high" => "High 10.00",
        "finish" => "Finish",
        _ => kind
    };

    public static double? StandardOf(string kind) => kind switch
    {
        "mid" => 7.00,
        "low" => 4.00,
        "high" => 10.00,
        _ => null
    };

    public static string? Next(string kind, bool skipHigh)
    {
        var index = Array.IndexOf(Kinds, kind);
        if (index < 0 || index >= Kinds.Length - 1)
        {
            return null;
        }

        var next = Kinds[index + 1];
        return skipHigh && next == "high" ? "finish" : next;
    }

    private static PhWizardStepDto Step(int order, string kind, string name, double? standard, bool required, bool clearsPrior) => new()
    {
        Order = order,
        Kind = kind,
        Name = name,
        Standard = standard,
        Required = required,
        ClearsPrior = clearsPrior
    };
}
