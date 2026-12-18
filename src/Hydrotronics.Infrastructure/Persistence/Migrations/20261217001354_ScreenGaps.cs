using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hydrotronics.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261217001354_ScreenGaps : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "CalibrationPauseReason",
            table: "DosingStates",
            type: "TEXT",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "CalibrationPaused",
            table: "DosingStates",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateTime>(
            name: "CalibrationPausedUtc",
            table: "DosingStates",
            type: "TEXT",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "AlertSeveritySpans",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                AlertId = table.Column<long>(type: "INTEGER", nullable: false),
                ParameterKey = table.Column<string>(type: "TEXT", maxLength: 80, nullable: true),
                Severity = table.Column<int>(type: "INTEGER", nullable: false),
                StartedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                EndedAt = table.Column<DateTime>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AlertSeveritySpans", x => x.Id);
                table.ForeignKey(
                    name: "FK_AlertSeveritySpans_Alerts_AlertId",
                    column: x => x.AlertId,
                    principalTable: "Alerts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "CalibrationSessions",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Metric = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                NodeId = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                SensorId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                Status = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                StepKind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                HighSkipped = table.Column<bool>(type: "INTEGER", nullable: false),
                PerformedBy = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                StartedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                FinishedUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CalibrationSessions", x => x.Id);
            });

        migrationBuilder.Sql("""
            INSERT INTO AlertSeveritySpans (AlertId, ParameterKey, Severity, StartedAt, EndedAt)
            SELECT Id, ParameterKey, Severity, CreatedAt, ClearedAt
            FROM Alerts
            WHERE Severity IN (1, 2);
            """);

        migrationBuilder.CreateIndex(
            name: "IX_AlertSeveritySpans_AlertId_StartedAt",
            table: "AlertSeveritySpans",
            columns: new[] { "AlertId", "StartedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_CalibrationSessions_Status",
            table: "CalibrationSessions",
            column: "Status");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AlertSeveritySpans");

        migrationBuilder.DropTable(
            name: "CalibrationSessions");

        migrationBuilder.DropColumn(
            name: "CalibrationPauseReason",
            table: "DosingStates");

        migrationBuilder.DropColumn(
            name: "CalibrationPaused",
            table: "DosingStates");

        migrationBuilder.DropColumn(
            name: "CalibrationPausedUtc",
            table: "DosingStates");
    }
}
