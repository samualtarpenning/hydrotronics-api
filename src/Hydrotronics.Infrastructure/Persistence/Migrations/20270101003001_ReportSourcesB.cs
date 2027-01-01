using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hydrotronics.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20270101003001_ReportSourcesB : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "DosingRecords",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                At = table.Column<DateTime>(type: "TEXT", nullable: false),
                Kind = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                AmountMl = table.Column<double>(type: "REAL", nullable: false),
                Source = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                Note = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                PhBefore = table.Column<double>(type: "REAL", nullable: true),
                PhAfter = table.Column<double>(type: "REAL", nullable: true),
                EcBefore = table.Column<double>(type: "REAL", nullable: true),
                EcAfter = table.Column<double>(type: "REAL", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DosingRecords", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Harvests",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Date = table.Column<string>(type: "TEXT", nullable: false),
                WeightGrams = table.Column<double>(type: "REAL", nullable: false),
                Count = table.Column<int>(type: "INTEGER", nullable: true),
                Grade = table.Column<string>(type: "TEXT", maxLength: 8, nullable: true),
                Note = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Harvests", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "StageHistory",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Stage = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                StartedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                EndedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                Note = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_StageHistory", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_DosingRecords_At",
            table: "DosingRecords",
            column: "At");

        migrationBuilder.CreateIndex(
            name: "IX_Harvests_Date",
            table: "Harvests",
            column: "Date");

        migrationBuilder.CreateIndex(
            name: "IX_StageHistory_StartedAt",
            table: "StageHistory",
            column: "StartedAt");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "DosingRecords");

        migrationBuilder.DropTable(
            name: "Harvests");

        migrationBuilder.DropTable(
            name: "StageHistory");
    }
}
