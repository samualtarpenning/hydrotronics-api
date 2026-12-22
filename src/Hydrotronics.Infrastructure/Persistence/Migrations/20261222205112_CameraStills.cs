using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hydrotronics.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261222205112_CameraStills : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "CameraStills",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                CapturedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                Slot = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                RelativePath = table.Column<string>(type: "TEXT", maxLength: 260, nullable: false),
                ContentType = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                SizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                Width = table.Column<int>(type: "INTEGER", nullable: true),
                Height = table.Column<int>(type: "INTEGER", nullable: true),
                TempC = table.Column<double>(type: "REAL", nullable: true),
                HumidityPct = table.Column<double>(type: "REAL", nullable: true),
                VpdKpa = table.Column<double>(type: "REAL", nullable: true),
                Ph = table.Column<double>(type: "REAL", nullable: true),
                Notes = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CameraStills", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_CameraStills_CapturedAtUtc",
            table: "CameraStills",
            column: "CapturedAtUtc");

        migrationBuilder.CreateIndex(
            name: "IX_CameraStills_Slot_CapturedAtUtc",
            table: "CameraStills",
            columns: new[] { "Slot", "CapturedAtUtc" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "CameraStills");
    }
}
