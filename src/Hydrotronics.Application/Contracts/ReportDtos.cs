namespace Hydrotronics.Application.Contracts;

public sealed class ReportPageDto<T>
{
    public List<T> Items { get; set; } = [];
    public int Total { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
}

public sealed class CapabilitiesDto
{
    public List<string> ReportSources { get; set; } = [];
    public List<CapabilitySourceDto> Sources { get; set; } = [];
}

public sealed class CapabilitySourceDto
{
    public string Id { get; set; } = "";
    public DateTimeOffset? Earliest { get; set; }
    public DateTimeOffset? Latest { get; set; }
    public int Count24h { get; set; }
}

public sealed class ActuatorCommandReportDto
{
    public long Id { get; set; }
    public DateTimeOffset Ts { get; set; }
    public string Actuator { get; set; } = "";
    public string State { get; set; } = "";
    public string Source { get; set; } = "";
    public Guid? RuleId { get; set; }
    public string? User { get; set; }
    public Guid? DeviceId { get; set; }
    public bool? Success { get; set; }
    public string? Error { get; set; }
    public string? Detail { get; set; }
}

public sealed class RuleHistoryDto
{
    public long Id { get; set; }
    public DateTimeOffset Ts { get; set; }
    public Guid RuleId { get; set; }
    public string RuleName { get; set; } = "";
    public string Action { get; set; } = "";
    public string Result { get; set; } = "";
    public string? Reason { get; set; }
}

public sealed class RssiHistoryDto
{
    public DateTimeOffset Ts { get; set; }
    public Guid DeviceId { get; set; }
    public string DeviceName { get; set; } = "";
    public double RssiDbm { get; set; }
    public int? MinDbm { get; set; }
    public int? MaxDbm { get; set; }
}

public sealed class RelayWattageDto
{
    public double? Lights { get; set; }
    public double? Pump { get; set; }
    public double? Fan { get; set; }
    public double? Exhaust { get; set; }
}
