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

public sealed class StageHistoryDto
{
    public long Id { get; set; }
    public string Stage { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public string? Note { get; set; }
}

public sealed class StageHistoryWriteRequest
{
    public string Stage { get; set; } = "";
    public DateTimeOffset? StartedAt { get; set; }
    public string? Note { get; set; }
}

public sealed class DosingRecordDto
{
    public long Id { get; set; }
    public DateTimeOffset Ts { get; set; }
    public string Kind { get; set; } = "";
    public double AmountMl { get; set; }
    public string Source { get; set; } = "";
    public string? Note { get; set; }
    public double? PhBefore { get; set; }
    public double? PhAfter { get; set; }
    public double? EcBefore { get; set; }
    public double? EcAfter { get; set; }
}

public sealed class DosingRecordWriteRequest
{
    public DateTimeOffset? Ts { get; set; }
    public DateTimeOffset? At { get; set; }
    public string Kind { get; set; } = "";
    public double AmountMl { get; set; }
    public string? Note { get; set; }
    public double? PhBefore { get; set; }
    public double? PhAfter { get; set; }
    public double? EcBefore { get; set; }
    public double? EcAfter { get; set; }
}

public sealed class HarvestDto
{
    public long Id { get; set; }
    public string Date { get; set; } = "";
    public double WeightGrams { get; set; }
    public int? Count { get; set; }
    public string? Grade { get; set; }
    public string? Note { get; set; }
}

public sealed class HarvestWriteRequest
{
    public string? Date { get; set; }
    public double? WeightGrams { get; set; }
    public int? Count { get; set; }
    public string? Grade { get; set; }
    public string? Note { get; set; }
}
