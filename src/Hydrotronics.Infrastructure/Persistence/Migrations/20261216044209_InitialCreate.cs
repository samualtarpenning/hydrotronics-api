using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hydrotronics.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261216044209_InitialCreate : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AlarmMemory",
            columns: table => new
            {
                Key = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                Severity = table.Column<int>(type: "INTEGER", nullable: false),
                Direction = table.Column<int>(type: "INTEGER", nullable: false),
                WarningSince = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                CriticalSince = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AlarmMemory", x => x.Key);
            });

        migrationBuilder.CreateTable(
            name: "Alerts",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Severity = table.Column<int>(type: "INTEGER", nullable: false),
                Category = table.Column<int>(type: "INTEGER", nullable: false),
                Key = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                Message = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                Value = table.Column<double>(type: "REAL", nullable: true),
                Threshold = table.Column<double>(type: "REAL", nullable: true),
                DeviceId = table.Column<Guid>(type: "TEXT", nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                AcknowledgedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                ClearedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                Active = table.Column<bool>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Alerts", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Commands",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                ActuatorId = table.Column<Guid>(type: "TEXT", nullable: false),
                DeviceId = table.Column<Guid>(type: "TEXT", nullable: false),
                RequestedOn = table.Column<bool>(type: "INTEGER", nullable: false),
                Source = table.Column<int>(type: "INTEGER", nullable: false),
                Reason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                IssuedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                Succeeded = table.Column<bool>(type: "INTEGER", nullable: false),
                Error = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                DurationSeconds = table.Column<int>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Commands", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Devices",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                Role = table.Column<int>(type: "INTEGER", nullable: false),
                Host = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                MacAddress = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                FirmwareVersion = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                CapabilitiesJson = table.Column<string>(type: "TEXT", nullable: false),
                LastSeenAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                Status = table.Column<int>(type: "INTEGER", nullable: false),
                ConfigJson = table.Column<string>(type: "TEXT", nullable: true),
                DeviceKey = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                ReportedIp = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                WifiSignalDbm = table.Column<int>(type: "INTEGER", nullable: true),
                UptimeSeconds = table.Column<long>(type: "INTEGER", nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Devices", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Documents",
            columns: table => new
            {
                Key = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                Json = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Documents", x => x.Key);
            });

        migrationBuilder.CreateTable(
            name: "HourlyAggregates",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                DeviceId = table.Column<Guid>(type: "TEXT", nullable: false),
                Metric = table.Column<int>(type: "INTEGER", nullable: false),
                HourStart = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                Min = table.Column<double>(type: "REAL", nullable: false),
                Max = table.Column<double>(type: "REAL", nullable: false),
                Average = table.Column<double>(type: "REAL", nullable: false),
                SampleCount = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_HourlyAggregates", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Interlocks",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                Priority = table.Column<int>(type: "INTEGER", nullable: false),
                Kind = table.Column<int>(type: "INTEGER", nullable: false),
                DeviceId = table.Column<Guid>(type: "TEXT", nullable: true),
                TargetActuatorId = table.Column<Guid>(type: "TEXT", nullable: true),
                TargetActuatorKind = table.Column<int>(type: "INTEGER", nullable: true),
                Metric = table.Column<int>(type: "INTEGER", nullable: true),
                Operator = table.Column<int>(type: "INTEGER", nullable: true),
                Anchor = table.Column<int>(type: "INTEGER", nullable: false),
                ThresholdParameterKey = table.Column<string>(type: "TEXT", maxLength: 80, nullable: true),
                Threshold = table.Column<double>(type: "REAL", nullable: true),
                MaxRunSeconds = table.Column<int>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Interlocks", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Readings",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                DeviceId = table.Column<Guid>(type: "TEXT", nullable: false),
                SensorId = table.Column<Guid>(type: "TEXT", nullable: true),
                Metric = table.Column<int>(type: "INTEGER", nullable: false),
                Value = table.Column<double>(type: "REAL", nullable: false),
                Unit = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                RecordedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                Source = table.Column<int>(type: "INTEGER", nullable: false),
                Quality = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Readings", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Settings",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                ActiveStageKey = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                CultivarType = table.Column<int>(type: "INTEGER", nullable: false),
                TimeZoneId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                PhotoperiodStart = table.Column<TimeOnly>(type: "TEXT", nullable: false),
                ProfilesImportedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                ProfileSchemaVersion = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Settings", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Stages",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Key = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                Description = table.Column<string>(type: "TEXT", nullable: false),
                SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                IsGrowthStage = table.Column<bool>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Stages", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Actuators",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                DeviceId = table.Column<Guid>(type: "TEXT", nullable: false),
                Kind = table.Column<int>(type: "INTEGER", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                RelayIndex = table.Column<int>(type: "INTEGER", nullable: false),
                IsOn = table.Column<bool>(type: "INTEGER", nullable: false),
                TurnedOnAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                StateChangedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                MaxRunSeconds = table.Column<int>(type: "INTEGER", nullable: true),
                MaxRunLatched = table.Column<bool>(type: "INTEGER", nullable: false),
                LastCommandSource = table.Column<int>(type: "INTEGER", nullable: true),
                LastCommandReason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Actuators", x => x.Id);
                table.ForeignKey(
                    name: "FK_Actuators_Devices_DeviceId",
                    column: x => x.DeviceId,
                    principalTable: "Devices",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Sensors",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                DeviceId = table.Column<Guid>(type: "TEXT", nullable: false),
                Metric = table.Column<int>(type: "INTEGER", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                Unit = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                Interface = table.Column<int>(type: "INTEGER", nullable: false),
                Driver = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                Channel = table.Column<int>(type: "INTEGER", nullable: false),
                Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                PhysicalMin = table.Column<double>(type: "REAL", nullable: true),
                PhysicalMax = table.Column<double>(type: "REAL", nullable: true),
                LastValidAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                LastFailureAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                LastFailureError = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                ActiveFault = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Sensors", x => x.Id);
                table.ForeignKey(
                    name: "FK_Sensors_Devices_DeviceId",
                    column: x => x.DeviceId,
                    principalTable: "Devices",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Setpoints",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                GrowStageId = table.Column<int>(type: "INTEGER", nullable: false),
                ParameterKey = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                Label = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                Unit = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                SensorBinding = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                Target = table.Column<double>(type: "REAL", nullable: true),
                RangeLow = table.Column<double>(type: "REAL", nullable: true),
                RangeHigh = table.Column<double>(type: "REAL", nullable: true),
                WarnLow = table.Column<double>(type: "REAL", nullable: true),
                WarnHigh = table.Column<double>(type: "REAL", nullable: true),
                CritLow = table.Column<double>(type: "REAL", nullable: true),
                CritHigh = table.Column<double>(type: "REAL", nullable: true),
                Hysteresis = table.Column<double>(type: "REAL", nullable: true),
                PersistenceSeconds = table.Column<int>(type: "INTEGER", nullable: true),
                CriticalPersistenceSeconds = table.Column<int>(type: "INTEGER", nullable: true),
                Basis = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                SourcesJson = table.Column<string>(type: "TEXT", nullable: false),
                Notes = table.Column<string>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Setpoints", x => x.Id);
                table.ForeignKey(
                    name: "FK_Setpoints_Stages_GrowStageId",
                    column: x => x.GrowStageId,
                    principalTable: "Stages",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Cycles",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                ActuatorId = table.Column<Guid>(type: "TEXT", nullable: false),
                Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                OnSeconds = table.Column<int>(type: "INTEGER", nullable: false),
                OffSeconds = table.Column<int>(type: "INTEGER", nullable: false),
                WindowStart = table.Column<TimeOnly>(type: "TEXT", nullable: true),
                WindowEnd = table.Column<TimeOnly>(type: "TEXT", nullable: true),
                Days = table.Column<int>(type: "INTEGER", nullable: false),
                AnchorUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                FollowLightWindow = table.Column<bool>(type: "INTEGER", nullable: false),
                LinkIrrigationCount = table.Column<bool>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Cycles", x => x.Id);
                table.ForeignKey(
                    name: "FK_Cycles_Actuators_ActuatorId",
                    column: x => x.ActuatorId,
                    principalTable: "Actuators",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "OneShots",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                ActuatorId = table.Column<Guid>(type: "TEXT", nullable: false),
                DesiredOn = table.Column<bool>(type: "INTEGER", nullable: false),
                EndsAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                CancelledAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                Reason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OneShots", x => x.Id);
                table.ForeignKey(
                    name: "FK_OneShots_Actuators_ActuatorId",
                    column: x => x.ActuatorId,
                    principalTable: "Actuators",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Overrides",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                ActuatorId = table.Column<Guid>(type: "TEXT", nullable: false),
                ForcedOn = table.Column<bool>(type: "INTEGER", nullable: false),
                ExpiresAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                ClearedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                Reason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Overrides", x => x.Id);
                table.ForeignKey(
                    name: "FK_Overrides_Actuators_ActuatorId",
                    column: x => x.ActuatorId,
                    principalTable: "Actuators",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Rules",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                TargetActuatorId = table.Column<Guid>(type: "TEXT", nullable: false),
                Phase = table.Column<int>(type: "INTEGER", nullable: false),
                Metric = table.Column<int>(type: "INTEGER", nullable: false),
                SourceDeviceId = table.Column<Guid>(type: "TEXT", nullable: true),
                Operator = table.Column<int>(type: "INTEGER", nullable: false),
                Anchor = table.Column<int>(type: "INTEGER", nullable: false),
                ThresholdParameterKey = table.Column<string>(type: "TEXT", maxLength: 80, nullable: true),
                AbsoluteThreshold = table.Column<double>(type: "REAL", nullable: true),
                DesiredOn = table.Column<bool>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Rules", x => x.Id);
                table.ForeignKey(
                    name: "FK_Rules_Actuators_TargetActuatorId",
                    column: x => x.TargetActuatorId,
                    principalTable: "Actuators",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Schedules",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                ActuatorId = table.Column<Guid>(type: "TEXT", nullable: false),
                Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                Days = table.Column<int>(type: "INTEGER", nullable: false),
                StartLocal = table.Column<TimeOnly>(type: "TEXT", nullable: false),
                EndLocal = table.Column<TimeOnly>(type: "TEXT", nullable: false),
                DesiredOn = table.Column<bool>(type: "INTEGER", nullable: false),
                FollowsPhotoperiod = table.Column<bool>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Schedules", x => x.Id);
                table.ForeignKey(
                    name: "FK_Schedules_Actuators_ActuatorId",
                    column: x => x.ActuatorId,
                    principalTable: "Actuators",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Actuators_DeviceId_RelayIndex",
            table: "Actuators",
            columns: new[] { "DeviceId", "RelayIndex" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Alerts_Active_CreatedAt",
            table: "Alerts",
            columns: new[] { "Active", "CreatedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_Commands_ActuatorId_IssuedAt",
            table: "Commands",
            columns: new[] { "ActuatorId", "IssuedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_Cycles_ActuatorId",
            table: "Cycles",
            column: "ActuatorId");

        migrationBuilder.CreateIndex(
            name: "IX_Devices_MacAddress",
            table: "Devices",
            column: "MacAddress");

        migrationBuilder.CreateIndex(
            name: "IX_HourlyAggregates_DeviceId_Metric_HourStart",
            table: "HourlyAggregates",
            columns: new[] { "DeviceId", "Metric", "HourStart" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_OneShots_ActuatorId_EndsAt",
            table: "OneShots",
            columns: new[] { "ActuatorId", "EndsAt" });

        migrationBuilder.CreateIndex(
            name: "IX_Overrides_ActuatorId",
            table: "Overrides",
            column: "ActuatorId");

        migrationBuilder.CreateIndex(
            name: "IX_Readings_DeviceId_Metric_RecordedAt",
            table: "Readings",
            columns: new[] { "DeviceId", "Metric", "RecordedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_Rules_TargetActuatorId",
            table: "Rules",
            column: "TargetActuatorId");

        migrationBuilder.CreateIndex(
            name: "IX_Schedules_ActuatorId",
            table: "Schedules",
            column: "ActuatorId");

        migrationBuilder.CreateIndex(
            name: "IX_Sensors_DeviceId_Metric_Channel",
            table: "Sensors",
            columns: new[] { "DeviceId", "Metric", "Channel" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Setpoints_GrowStageId_ParameterKey",
            table: "Setpoints",
            columns: new[] { "GrowStageId", "ParameterKey" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Stages_Key",
            table: "Stages",
            column: "Key",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AlarmMemory");

        migrationBuilder.DropTable(
            name: "Alerts");

        migrationBuilder.DropTable(
            name: "Commands");

        migrationBuilder.DropTable(
            name: "Cycles");

        migrationBuilder.DropTable(
            name: "Documents");

        migrationBuilder.DropTable(
            name: "HourlyAggregates");

        migrationBuilder.DropTable(
            name: "Interlocks");

        migrationBuilder.DropTable(
            name: "OneShots");

        migrationBuilder.DropTable(
            name: "Overrides");

        migrationBuilder.DropTable(
            name: "Readings");

        migrationBuilder.DropTable(
            name: "Rules");

        migrationBuilder.DropTable(
            name: "Schedules");

        migrationBuilder.DropTable(
            name: "Sensors");

        migrationBuilder.DropTable(
            name: "Setpoints");

        migrationBuilder.DropTable(
            name: "Settings");

        migrationBuilder.DropTable(
            name: "Actuators");

        migrationBuilder.DropTable(
            name: "Stages");

        migrationBuilder.DropTable(
            name: "Devices");
    }
}
