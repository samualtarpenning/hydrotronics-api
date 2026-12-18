using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hydrotronics.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261216053856_RestartRehydration : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "EndReason",
            table: "Overrides",
            type: "TEXT",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "EndReason",
            table: "OneShots",
            type: "TEXT",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "Continuous",
            table: "Actuators",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateTime>(
            name: "DesiredExpiresUtc",
            table: "Actuators",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "DesiredOn",
            table: "Actuators",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "DesiredReason",
            table: "Actuators",
            type: "TEXT",
            maxLength: 500,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "DesiredSource",
            table: "Actuators",
            type: "TEXT",
            maxLength: 32,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "Doses",
            columns: table => new
            {
                DoseId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                NodeId = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                ActuatorId = table.Column<Guid>(type: "TEXT", nullable: false),
                Substance = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                RequestedMl = table.Column<double>(type: "REAL", nullable: true),
                DeliveredMl = table.Column<double>(type: "REAL", nullable: true),
                Status = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                StartedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                EndedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                AbortCause = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Doses", x => x.DoseId);
            });

        migrationBuilder.CreateTable(
            name: "DosingStates",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Locked = table.Column<bool>(type: "INTEGER", nullable: false),
                LockReason = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                StartedCount = table.Column<int>(type: "INTEGER", nullable: false),
                CompletedCount = table.Column<int>(type: "INTEGER", nullable: false),
                AbortedCount = table.Column<int>(type: "INTEGER", nullable: false),
                LockedUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DosingStates", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "RestartEvents",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Component = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                ComponentId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                Reason = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                BootId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                PreviousBootId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                DowntimeSeconds = table.Column<int>(type: "INTEGER", nullable: true),
                CachedRevision = table.Column<long>(type: "INTEGER", nullable: true),
                CachedHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                OccurredUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                RecordedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RestartEvents", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "ServerRuntime",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                StartedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                CleanShutdown = table.Column<bool>(type: "INTEGER", nullable: false),
                LastSeenUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                SnapshotSeq = table.Column<long>(type: "INTEGER", nullable: false),
                BootId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ServerRuntime", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "StateRevisions",
            columns: table => new
            {
                Scope = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                Revision = table.Column<long>(type: "INTEGER", nullable: false),
                UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_StateRevisions", x => x.Scope);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Doses_Status",
            table: "Doses",
            column: "Status");

        migrationBuilder.CreateIndex(
            name: "IX_RestartEvents_RecordedUtc",
            table: "RestartEvents",
            column: "RecordedUtc");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Doses");

        migrationBuilder.DropTable(
            name: "DosingStates");

        migrationBuilder.DropTable(
            name: "RestartEvents");

        migrationBuilder.DropTable(
            name: "ServerRuntime");

        migrationBuilder.DropTable(
            name: "StateRevisions");

        migrationBuilder.DropColumn(
            name: "EndReason",
            table: "Overrides");

        migrationBuilder.DropColumn(
            name: "EndReason",
            table: "OneShots");

        migrationBuilder.DropColumn(
            name: "Continuous",
            table: "Actuators");

        migrationBuilder.DropColumn(
            name: "DesiredExpiresUtc",
            table: "Actuators");

        migrationBuilder.DropColumn(
            name: "DesiredOn",
            table: "Actuators");

        migrationBuilder.DropColumn(
            name: "DesiredReason",
            table: "Actuators");

        migrationBuilder.DropColumn(
            name: "DesiredSource",
            table: "Actuators");
    }
}
