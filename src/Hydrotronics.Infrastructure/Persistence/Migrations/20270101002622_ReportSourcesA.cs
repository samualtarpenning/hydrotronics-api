using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hydrotronics.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20270101002622_ReportSourcesA : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "LatencyMs",
            table: "Commands",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ReportSource",
            table: "Commands",
            type: "TEXT",
            maxLength: 16,
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "RuleId",
            table: "Commands",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "RuleName",
            table: "Commands",
            type: "TEXT",
            maxLength: 200,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "User",
            table: "Commands",
            type: "TEXT",
            maxLength: 200,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "RelayWattages",
            columns: table => new
            {
                Actuator = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                Watts = table.Column<double>(type: "REAL", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RelayWattages", x => x.Actuator);
            });

        migrationBuilder.CreateTable(
            name: "RssiHourly",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                DeviceId = table.Column<Guid>(type: "TEXT", nullable: false),
                HourStart = table.Column<DateTime>(type: "TEXT", nullable: false),
                MinDbm = table.Column<int>(type: "INTEGER", nullable: false),
                MaxDbm = table.Column<int>(type: "INTEGER", nullable: false),
                AvgDbm = table.Column<double>(type: "REAL", nullable: false),
                Samples = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RssiHourly", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "RssiSamples",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                DeviceId = table.Column<Guid>(type: "TEXT", nullable: false),
                At = table.Column<DateTime>(type: "TEXT", nullable: false),
                RssiDbm = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RssiSamples", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "RuleHistory",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                At = table.Column<DateTime>(type: "TEXT", nullable: false),
                RuleId = table.Column<Guid>(type: "TEXT", nullable: false),
                RuleName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                Action = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                Result = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                Reason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                Actuator = table.Column<string>(type: "TEXT", maxLength: 16, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RuleHistory", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_RssiHourly_DeviceId_HourStart",
            table: "RssiHourly",
            columns: new[] { "DeviceId", "HourStart" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_RssiSamples_DeviceId_At",
            table: "RssiSamples",
            columns: new[] { "DeviceId", "At" });

        migrationBuilder.CreateIndex(
            name: "IX_RuleHistory_At",
            table: "RuleHistory",
            column: "At");

        migrationBuilder.CreateIndex(
            name: "IX_RuleHistory_RuleId_At",
            table: "RuleHistory",
            columns: new[] { "RuleId", "At" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "RelayWattages");

        migrationBuilder.DropTable(
            name: "RssiHourly");

        migrationBuilder.DropTable(
            name: "RssiSamples");

        migrationBuilder.DropTable(
            name: "RuleHistory");

        migrationBuilder.DropColumn(
            name: "LatencyMs",
            table: "Commands");

        migrationBuilder.DropColumn(
            name: "ReportSource",
            table: "Commands");

        migrationBuilder.DropColumn(
            name: "RuleId",
            table: "Commands");

        migrationBuilder.DropColumn(
            name: "RuleName",
            table: "Commands");

        migrationBuilder.DropColumn(
            name: "User",
            table: "Commands");
    }
}
