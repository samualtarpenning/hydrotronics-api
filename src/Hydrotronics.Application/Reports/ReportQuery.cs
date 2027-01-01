using Hydrotronics.Application.Exceptions;

namespace Hydrotronics.Application.Reports;

public sealed record ReportWindow(DateTimeOffset From, DateTimeOffset To, int Page, int PageSize);

public static class ReportQuery
{
    public const int DefaultPageSize = 100;
    public const int MaxPageSize = 500;
    public const int MaxSpanDays = 366;

    public static ReportWindow Resolve(
        DateTimeOffset now,
        DateTimeOffset? from,
        DateTimeOffset? to,
        int? page,
        int? pageSize)
    {
        var end = (to ?? now).ToUniversalTime();
        var start = (from ?? end.AddDays(-7)).ToUniversalTime();
        if (end < start)
        {
            throw new AppValidationException("Report 'to' is before 'from'.");
        }

        if (end - start > TimeSpan.FromDays(MaxSpanDays))
        {
            throw new AppValidationException("Report span cannot exceed 366 days.");
        }

        var resolvedPage = page is null or < 1 ? 1 : page.Value;
        var resolvedSize = pageSize is null or <= 0 ? DefaultPageSize : Math.Min(pageSize.Value, MaxPageSize);
        return new ReportWindow(start, end, resolvedPage, resolvedSize);
    }
}

public static class ReportSources
{
    public static readonly string[] ActuatorTokens = ["lights", "pump", "fan", "exhaust"];
    public static readonly string[] StageTokens = ["propagation", "vegetative", "flowering", "fruiting", "dormant"];
    public static readonly string[] DoseKinds = ["nutrientA", "nutrientB", "phUp", "phDown", "other"];
    public static readonly string[] HarvestGrades = ["A", "B", "cull"];

    public static string ActuatorToken(Domain.ActuatorKind kind) => kind switch
    {
        Domain.ActuatorKind.Light => "lights",
        Domain.ActuatorKind.Pump => "pump",
        Domain.ActuatorKind.Fan => "fan",
        Domain.ActuatorKind.Exhaust => "exhaust",
        _ => "exhaust"
    };

    public static bool TryActuator(string? text, out Domain.ActuatorKind kind)
    {
        switch (text?.Trim().ToLowerInvariant())
        {
            case "lights" or "light":
                kind = Domain.ActuatorKind.Light;
                return true;
            case "pump":
                kind = Domain.ActuatorKind.Pump;
                return true;
            case "fan":
                kind = Domain.ActuatorKind.Fan;
                return true;
            case "exhaust":
                kind = Domain.ActuatorKind.Exhaust;
                return true;
            default:
                kind = default;
                return false;
        }
    }

    public static string CommandSourceToken(Domain.CommandSource source) => source switch
    {
        Domain.CommandSource.ManualOverride or Domain.CommandSource.OneShot => "manual",
        Domain.CommandSource.TimerRule or Domain.CommandSource.Schedule or Domain.CommandSource.Cycle => "timer",
        Domain.CommandSource.Automation => "rule",
        _ => "system"
    };
}
