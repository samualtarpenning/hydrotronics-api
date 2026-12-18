using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hydrotronics.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261216052600_UiDataMatch : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "AlarmWhenCritical",
            table: "Setpoints",
            type: "TEXT",
            maxLength: 500,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "AlarmWhenWarning",
            table: "Setpoints",
            type: "TEXT",
            maxLength: 500,
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "IsCustomized",
            table: "Setpoints",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "LowSideAlarmActiveWhen",
            table: "Setpoints",
            type: "TEXT",
            maxLength: 500,
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "Installed",
            table: "Sensors",
            type: "INTEGER",
            nullable: false,
            defaultValue: true);

        migrationBuilder.AddColumn<string>(
            name: "SensorId",
            table: "Sensors",
            type: "TEXT",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "NodeId",
            table: "Devices",
            type: "TEXT",
            maxLength: 32,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "AcknowledgedBy",
            table: "Alerts",
            type: "TEXT",
            maxLength: 200,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Detail",
            table: "Alerts",
            type: "TEXT",
            maxLength: 2000,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Direction",
            table: "Alerts",
            type: "TEXT",
            maxLength: 16,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Note",
            table: "Alerts",
            type: "TEXT",
            maxLength: 2000,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ParameterKey",
            table: "Alerts",
            type: "TEXT",
            maxLength: 80,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "TargetText",
            table: "Alerts",
            type: "TEXT",
            maxLength: 300,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Title",
            table: "Alerts",
            type: "TEXT",
            maxLength: 200,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Unit",
            table: "Alerts",
            type: "TEXT",
            maxLength: 32,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "ActuatorEvents",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                ActuatorId = table.Column<Guid>(type: "TEXT", nullable: false),
                IsOn = table.Column<bool>(type: "INTEGER", nullable: false),
                Source = table.Column<int>(type: "INTEGER", nullable: false),
                At = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ActuatorEvents", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Calibrations",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                SensorId = table.Column<Guid>(type: "TEXT", nullable: false),
                Metric = table.Column<int>(type: "INTEGER", nullable: false),
                Kind = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                PerformedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                PerformedBy = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                PointsJson = table.Column<string>(type: "TEXT", nullable: true),
                Result = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                NextDueUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                Notes = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Calibrations", x => x.Id);
                table.ForeignKey(
                    name: "FK_Calibrations_Sensors_SensorId",
                    column: x => x.SensorId,
                    principalTable: "Sensors",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "SafetyLatches",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                DeviceId = table.Column<Guid>(type: "TEXT", nullable: true),
                NodeId = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                CutoffId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                State = table.Column<int>(type: "INTEGER", nullable: false),
                InputActive = table.Column<bool>(type: "INTEGER", nullable: false),
                InputKnown = table.Column<bool>(type: "INTEGER", nullable: false),
                LastRefusalReason = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                LatchedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                AckBy = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                AckUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                AckNote = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                ClearSentUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                ClearedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                AckCommandId = table.Column<string>(type: "TEXT", maxLength: 80, nullable: true),
                AckFingerprint = table.Column<string>(type: "TEXT", nullable: true),
                AckHttpStatus = table.Column<int>(type: "INTEGER", nullable: true),
                AckResponseJson = table.Column<string>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SafetyLatches", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Devices_NodeId",
            table: "Devices",
            column: "NodeId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_ActuatorEvents_ActuatorId_At",
            table: "ActuatorEvents",
            columns: new[] { "ActuatorId", "At" });

        migrationBuilder.CreateIndex(
            name: "IX_Calibrations_SensorId_PerformedUtc",
            table: "Calibrations",
            columns: new[] { "SensorId", "PerformedUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_SafetyLatches_NodeId_CutoffId",
            table: "SafetyLatches",
            columns: new[] { "NodeId", "CutoffId" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ActuatorEvents");

        migrationBuilder.DropTable(
            name: "Calibrations");

        migrationBuilder.DropTable(
            name: "SafetyLatches");

        migrationBuilder.DropIndex(
            name: "IX_Devices_NodeId",
            table: "Devices");

        migrationBuilder.DropColumn(
            name: "AlarmWhenCritical",
            table: "Setpoints");

        migrationBuilder.DropColumn(
            name: "AlarmWhenWarning",
            table: "Setpoints");

        migrationBuilder.DropColumn(
            name: "IsCustomized",
            table: "Setpoints");

        migrationBuilder.DropColumn(
            name: "LowSideAlarmActiveWhen",
            table: "Setpoints");

        migrationBuilder.DropColumn(
            name: "Installed",
            table: "Sensors");

        migrationBuilder.DropColumn(
            name: "SensorId",
            table: "Sensors");

        migrationBuilder.DropColumn(
            name: "NodeId",
            table: "Devices");

        migrationBuilder.DropColumn(
            name: "AcknowledgedBy",
            table: "Alerts");

        migrationBuilder.DropColumn(
            name: "Detail",
            table: "Alerts");

        migrationBuilder.DropColumn(
            name: "Direction",
            table: "Alerts");

        migrationBuilder.DropColumn(
            name: "Note",
            table: "Alerts");

        migrationBuilder.DropColumn(
            name: "ParameterKey",
            table: "Alerts");

        migrationBuilder.DropColumn(
            name: "TargetText",
            table: "Alerts");

        migrationBuilder.DropColumn(
            name: "Title",
            table: "Alerts");

        migrationBuilder.DropColumn(
            name: "Unit",
            table: "Alerts");
    }
}
