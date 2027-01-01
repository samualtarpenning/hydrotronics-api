using Hydrotronics.Domain;
using Microsoft.EntityFrameworkCore;

namespace Hydrotronics.Infrastructure.Persistence;

public sealed class HydrotronicsDbContext(DbContextOptions<HydrotronicsDbContext> options) : DbContext(options)
{
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<Sensor> Sensors => Set<Sensor>();
    public DbSet<Actuator> Actuators => Set<Actuator>();
    public DbSet<SensorReading> Readings => Set<SensorReading>();
    public DbSet<HourlyAggregate> HourlyAggregates => Set<HourlyAggregate>();
    public DbSet<ActuatorCommand> Commands => Set<ActuatorCommand>();
    public DbSet<Schedule> Schedules => Set<Schedule>();
    public DbSet<CycleTimer> Cycles => Set<CycleTimer>();
    public DbSet<OneShotTimer> OneShots => Set<OneShotTimer>();
    public DbSet<ManualOverride> Overrides => Set<ManualOverride>();
    public DbSet<AutomationRule> Rules => Set<AutomationRule>();
    public DbSet<SafetyInterlock> Interlocks => Set<SafetyInterlock>();
    public DbSet<AlertEvent> Alerts => Set<AlertEvent>();
    public DbSet<AlertSeveritySpan> AlertSeveritySpans => Set<AlertSeveritySpan>();
    public DbSet<AlarmMemoryRow> AlarmMemory => Set<AlarmMemoryRow>();
    public DbSet<GrowStage> Stages => Set<GrowStage>();
    public DbSet<ParameterSetpoint> Setpoints => Set<ParameterSetpoint>();
    public DbSet<GrowSettings> Settings => Set<GrowSettings>();
    public DbSet<SystemDocument> Documents => Set<SystemDocument>();
    public DbSet<ActuatorEvent> ActuatorEvents => Set<ActuatorEvent>();
    public DbSet<SafetyLatch> SafetyLatches => Set<SafetyLatch>();
    public DbSet<CalibrationRecord> Calibrations => Set<CalibrationRecord>();
    public DbSet<CalibrationSession> CalibrationSessions => Set<CalibrationSession>();
    public DbSet<RestartEvent> RestartEvents => Set<RestartEvent>();
    public DbSet<ServerRuntime> ServerRuntime => Set<ServerRuntime>();
    public DbSet<DoseRecord> Doses => Set<DoseRecord>();
    public DbSet<DosingState> DosingStates => Set<DosingState>();
    public DbSet<StateRevision> StateRevisions => Set<StateRevision>();
    public DbSet<CameraStill> CameraStills => Set<CameraStill>();
    public DbSet<RuleHistoryEntry> RuleHistory => Set<RuleHistoryEntry>();
    public DbSet<RssiSample> RssiSamples => Set<RssiSample>();
    public DbSet<RssiHourly> RssiHourly => Set<RssiHourly>();
    public DbSet<RelayWattage> RelayWattages => Set<RelayWattage>();
    public DbSet<StageHistoryEntry> StageHistory => Set<StageHistoryEntry>();
    public DbSet<DosingReportRecord> DosingRecords => Set<DosingReportRecord>();
    public DbSet<HarvestRecord> Harvests => Set<HarvestRecord>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcDateTimeOffsetConverter>();
        configurationBuilder.Properties<DateTimeOffset?>().HaveConversion<NullableUtcDateTimeOffsetConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Device>(entity =>
        {
            entity.Property(x => x.Name).HasMaxLength(200);
            entity.Property(x => x.Host).HasMaxLength(256);
            entity.Property(x => x.MacAddress).HasMaxLength(32);
            entity.Property(x => x.FirmwareVersion).HasMaxLength(64);
            entity.Property(x => x.DeviceKey).HasMaxLength(128);
            entity.Property(x => x.ReportedIp).HasMaxLength(64);
            entity.Property(x => x.NodeId).HasMaxLength(32);
            entity.HasIndex(x => x.MacAddress);
            entity.HasIndex(x => x.NodeId).IsUnique();
        });

        modelBuilder.Entity<Sensor>(entity =>
        {
            entity.Property(x => x.Name).HasMaxLength(200);
            entity.Property(x => x.Unit).HasMaxLength(32);
            entity.Property(x => x.Driver).HasMaxLength(64);
            entity.Property(x => x.SensorId).HasMaxLength(64);
            entity.Property(x => x.Installed).HasDefaultValue(true);
            entity.Property(x => x.ActiveFault).HasMaxLength(64);
            entity.Property(x => x.LastFailureError).HasMaxLength(200);
            entity.HasIndex(x => new { x.DeviceId, x.Metric, x.Channel }).IsUnique();
            entity.HasOne(x => x.Device).WithMany(x => x.Sensors).HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Actuator>(entity =>
        {
            entity.Property(x => x.Name).HasMaxLength(200);
            entity.Property(x => x.LastCommandReason).HasMaxLength(500);
            entity.HasIndex(x => new { x.DeviceId, x.RelayIndex }).IsUnique();
            entity.HasOne(x => x.Device).WithMany(x => x.Actuators).HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SensorReading>(entity =>
        {
            entity.Property(x => x.Unit).HasMaxLength(32);
            entity.HasIndex(x => new { x.DeviceId, x.Metric, x.RecordedAt });
        });

        modelBuilder.Entity<HourlyAggregate>(entity =>
        {
            entity.HasIndex(x => new { x.DeviceId, x.Metric, x.HourStart }).IsUnique();
        });

        modelBuilder.Entity<ActuatorCommand>(entity =>
        {
            entity.Property(x => x.Reason).HasMaxLength(500);
            entity.Property(x => x.Error).HasMaxLength(500);
            entity.HasIndex(x => new { x.ActuatorId, x.IssuedAt });
            entity.Property(x => x.RuleName).HasMaxLength(200);
            entity.Property(x => x.User).HasMaxLength(200);
            entity.Property(x => x.ReportSource).HasMaxLength(16);
        });

        modelBuilder.Entity<ActuatorEvent>(entity =>
        {
            entity.HasIndex(x => new { x.ActuatorId, x.At });
        });

        modelBuilder.Entity<Schedule>(entity =>
        {
            entity.Property(x => x.Name).HasMaxLength(200);
            entity.HasOne(x => x.Actuator).WithMany().HasForeignKey(x => x.ActuatorId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CycleTimer>(entity =>
        {
            entity.Property(x => x.Name).HasMaxLength(200);
            entity.HasOne(x => x.Actuator).WithMany().HasForeignKey(x => x.ActuatorId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<OneShotTimer>(entity =>
        {
            entity.Property(x => x.Reason).HasMaxLength(500);
            entity.HasIndex(x => new { x.ActuatorId, x.EndsAt });
            entity.HasOne(x => x.Actuator).WithMany().HasForeignKey(x => x.ActuatorId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ManualOverride>(entity =>
        {
            entity.Property(x => x.Reason).HasMaxLength(500);
            entity.HasOne(x => x.Actuator).WithMany().HasForeignKey(x => x.ActuatorId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AutomationRule>(entity =>
        {
            entity.Property(x => x.Name).HasMaxLength(200);
            entity.Property(x => x.ThresholdParameterKey).HasMaxLength(80);
            entity.HasOne(x => x.TargetActuator).WithMany().HasForeignKey(x => x.TargetActuatorId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SafetyInterlock>(entity =>
        {
            entity.Property(x => x.Name).HasMaxLength(200);
            entity.Property(x => x.ThresholdParameterKey).HasMaxLength(80);
        });

        modelBuilder.Entity<AlertEvent>(entity =>
        {
            entity.Property(x => x.Key).HasMaxLength(120);
            entity.Property(x => x.Message).HasMaxLength(2000);
            entity.Property(x => x.Title).HasMaxLength(200);
            entity.Property(x => x.Detail).HasMaxLength(2000);
            entity.Property(x => x.ParameterKey).HasMaxLength(80);
            entity.Property(x => x.Unit).HasMaxLength(32);
            entity.Property(x => x.Direction).HasMaxLength(16);
            entity.Property(x => x.Note).HasMaxLength(2000);
            entity.Property(x => x.AcknowledgedBy).HasMaxLength(200);
            entity.Property(x => x.TargetText).HasMaxLength(300);
            entity.HasIndex(x => new { x.Active, x.CreatedAt });
        });

        modelBuilder.Entity<AlertSeveritySpan>(entity =>
        {
            entity.Property(x => x.ParameterKey).HasMaxLength(80);
            entity.HasIndex(x => new { x.AlertId, x.StartedAt });
            entity.HasOne(x => x.Alert).WithMany().HasForeignKey(x => x.AlertId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AlarmMemoryRow>(entity =>
        {
            entity.HasKey(x => x.Key);
            entity.Property(x => x.Key).HasMaxLength(80);
        });

        modelBuilder.Entity<GrowStage>(entity =>
        {
            entity.Property(x => x.Key).HasMaxLength(64);
            entity.Property(x => x.Name).HasMaxLength(300);
            entity.HasIndex(x => x.Key).IsUnique();
        });

        modelBuilder.Entity<ParameterSetpoint>(entity =>
        {
            entity.Property(x => x.ParameterKey).HasMaxLength(80);
            entity.Property(x => x.Label).HasMaxLength(300);
            entity.Property(x => x.Unit).HasMaxLength(32);
            entity.Property(x => x.SensorBinding).HasMaxLength(64);
            entity.Property(x => x.Basis).HasMaxLength(64);
            entity.Property(x => x.AlarmWhenWarning).HasMaxLength(500);
            entity.Property(x => x.AlarmWhenCritical).HasMaxLength(500);
            entity.Property(x => x.LowSideAlarmActiveWhen).HasMaxLength(500);
            entity.HasIndex(x => new { x.GrowStageId, x.ParameterKey }).IsUnique();
            entity.HasOne(x => x.GrowStage).WithMany(x => x.Setpoints).HasForeignKey(x => x.GrowStageId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<GrowSettings>(entity =>
        {
            entity.Property(x => x.ActiveStageKey).HasMaxLength(64);
            entity.Property(x => x.TimeZoneId).HasMaxLength(64);
            entity.Property(x => x.ProfileSchemaVersion).HasMaxLength(64);
            entity.Property(x => x.NtpEnabled);
            entity.Property(x => x.ManualUtcOffsetTicks);
        });

        modelBuilder.Entity<SystemDocument>(entity =>
        {
            entity.HasKey(x => x.Key);
            entity.Property(x => x.Key).HasMaxLength(64);
        });

        modelBuilder.Entity<SafetyLatch>(entity =>
        {
            entity.Property(x => x.NodeId).HasMaxLength(32);
            entity.Property(x => x.CutoffId).HasMaxLength(64);
            entity.Property(x => x.LastRefusalReason).HasMaxLength(64);
            entity.Property(x => x.AckBy).HasMaxLength(200);
            entity.Property(x => x.AckNote).HasMaxLength(2000);
            entity.Property(x => x.AckCommandId).HasMaxLength(80);
            entity.HasIndex(x => new { x.NodeId, x.CutoffId }).IsUnique();
        });

        modelBuilder.Entity<CalibrationRecord>(entity =>
        {
            entity.Property(x => x.Kind).HasMaxLength(64);
            entity.Property(x => x.PerformedBy).HasMaxLength(200);
            entity.Property(x => x.Result).HasMaxLength(64);
            entity.Property(x => x.Notes).HasMaxLength(2000);
            entity.HasIndex(x => new { x.SensorId, x.PerformedUtc });
            entity.HasOne(x => x.Sensor).WithMany().HasForeignKey(x => x.SensorId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CalibrationSession>(entity =>
        {
            entity.Property(x => x.Metric).HasMaxLength(32);
            entity.Property(x => x.NodeId).HasMaxLength(32);
            entity.Property(x => x.SensorId).HasMaxLength(64);
            entity.Property(x => x.Status).HasMaxLength(16);
            entity.Property(x => x.StepKind).HasMaxLength(16);
            entity.Property(x => x.PerformedBy).HasMaxLength(200);
            entity.HasIndex(x => x.Status);
        });

        modelBuilder.Entity<Actuator>(entity =>
        {
            entity.Property(x => x.DesiredSource).HasMaxLength(32);
            entity.Property(x => x.DesiredReason).HasMaxLength(500);
            entity.Property(x => x.Continuous).HasDefaultValue(false);
        });

        modelBuilder.Entity<OneShotTimer>(entity =>
        {
            entity.Property(x => x.EndReason).HasMaxLength(64);
        });

        modelBuilder.Entity<ManualOverride>(entity =>
        {
            entity.Property(x => x.EndReason).HasMaxLength(64);
        });

        modelBuilder.Entity<RestartEvent>(entity =>
        {
            entity.Property(x => x.Component).HasMaxLength(16);
            entity.Property(x => x.ComponentId).HasMaxLength(64);
            entity.Property(x => x.Reason).HasMaxLength(64);
            entity.Property(x => x.BootId).HasMaxLength(64);
            entity.Property(x => x.PreviousBootId).HasMaxLength(64);
            entity.Property(x => x.CachedHash).HasMaxLength(64);
            entity.HasIndex(x => x.RecordedUtc);
        });

        modelBuilder.Entity<ServerRuntime>(entity =>
        {
            entity.Property(x => x.BootId).HasMaxLength(64);
        });

        modelBuilder.Entity<DoseRecord>(entity =>
        {
            entity.HasKey(x => x.DoseId);
            entity.Property(x => x.DoseId).HasMaxLength(64);
            entity.Property(x => x.NodeId).HasMaxLength(32);
            entity.Property(x => x.Substance).HasMaxLength(64);
            entity.Property(x => x.Status).HasMaxLength(16);
            entity.Property(x => x.AbortCause).HasMaxLength(32);
            entity.HasIndex(x => x.Status);
        });

        modelBuilder.Entity<DosingState>(entity =>
        {
            entity.Property(x => x.LockReason).HasMaxLength(64);
            entity.Property(x => x.CalibrationPauseReason).HasMaxLength(64);
        });

        modelBuilder.Entity<StateRevision>(entity =>
        {
            entity.HasKey(x => x.Scope);
            entity.Property(x => x.Scope).HasMaxLength(80);
        });

        modelBuilder.Entity<CameraStill>(entity =>
        {
            entity.ToTable("CameraStills");
            entity.Property(x => x.Slot).HasMaxLength(16);
            entity.Property(x => x.RelativePath).HasMaxLength(260);
            entity.Property(x => x.ContentType).HasMaxLength(64);
            entity.Property(x => x.Notes).HasMaxLength(2000);
            entity.HasIndex(x => x.CapturedAtUtc);
            entity.HasIndex(x => new { x.Slot, x.CapturedAtUtc });
        });

        modelBuilder.Entity<RuleHistoryEntry>(entity =>
        {
            entity.ToTable("RuleHistory");
            entity.Property(x => x.RuleName).HasMaxLength(200);
            entity.Property(x => x.Action).HasMaxLength(16);
            entity.Property(x => x.Result).HasMaxLength(16);
            entity.Property(x => x.Reason).HasMaxLength(500);
            entity.Property(x => x.Actuator).HasMaxLength(16);
            entity.HasIndex(x => x.At);
            entity.HasIndex(x => new { x.RuleId, x.At });
        });

        modelBuilder.Entity<RssiSample>(entity =>
        {
            entity.ToTable("RssiSamples");
            entity.HasIndex(x => new { x.DeviceId, x.At });
        });

        modelBuilder.Entity<RssiHourly>(entity =>
        {
            entity.ToTable("RssiHourly");
            entity.HasIndex(x => new { x.DeviceId, x.HourStart }).IsUnique();
        });

        modelBuilder.Entity<RelayWattage>(entity =>
        {
            entity.ToTable("RelayWattages");
            entity.HasKey(x => x.Actuator);
            entity.Property(x => x.Actuator).HasMaxLength(16);
        });

        modelBuilder.Entity<StageHistoryEntry>(entity =>
        {
            entity.ToTable("StageHistory");
            entity.Property(x => x.Stage).HasMaxLength(32);
            entity.Property(x => x.Note).HasMaxLength(2000);
            entity.HasIndex(x => x.StartedAt);
        });

        modelBuilder.Entity<DosingReportRecord>(entity =>
        {
            entity.ToTable("DosingRecords");
            entity.Property(x => x.Kind).HasMaxLength(32);
            entity.Property(x => x.Source).HasMaxLength(16);
            entity.Property(x => x.Note).HasMaxLength(2000);
            entity.HasIndex(x => x.At);
        });

        modelBuilder.Entity<HarvestRecord>(entity =>
        {
            entity.ToTable("Harvests");
            entity.Property(x => x.Date).HasConversion(
                value => value.ToString("yyyy-MM-dd"),
                value => DateOnly.Parse(value));
            entity.Property(x => x.Grade).HasMaxLength(8);
            entity.Property(x => x.Note).HasMaxLength(2000);
            entity.HasIndex(x => x.Date);
        });
    }
}

public sealed class UtcDateTimeOffsetConverter : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTimeOffset, DateTime>
{
    public UtcDateTimeOffsetConverter()
        : base(
            value => value.UtcDateTime,
            value => new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)))
    {
    }
}

public sealed class NullableUtcDateTimeOffsetConverter : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTimeOffset?, DateTime?>
{
    public NullableUtcDateTimeOffsetConverter()
        : base(
            value => value.HasValue ? value.Value.UtcDateTime : null,
            value => value.HasValue ? new DateTimeOffset(DateTime.SpecifyKind(value.Value, DateTimeKind.Utc)) : null)
    {
    }
}

public sealed class HydrotronicsDbContextFactory : Microsoft.EntityFrameworkCore.Design.IDesignTimeDbContextFactory<HydrotronicsDbContext>
{
    public HydrotronicsDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<HydrotronicsDbContext>()
            .UseSqlite("Data Source=hydrotronics.design.db")
            .Options;
        return new HydrotronicsDbContext(options);
    }
}
