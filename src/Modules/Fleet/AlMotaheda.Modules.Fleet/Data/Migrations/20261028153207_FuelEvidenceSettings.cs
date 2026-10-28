using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Fleet.Data.Migrations
{
    /// <inheritdoc />
    internal partial class FuelEvidenceSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "PumpDisplayRequired",
                schema: "fleet",
                table: "VehicleExpense",
                type: "bit",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ReceiptRequired",
                schema: "fleet",
                table: "VehicleExpense",
                type: "bit",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "VehicleAtPumpRequired",
                schema: "fleet",
                table: "VehicleExpense",
                type: "bit",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FuelEvidenceSettings",
                schema: "fleet",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    ReceiptRequired = table.Column<bool>(type: "bit", nullable: false),
                    PumpDisplayRequired = table.Column<bool>(type: "bit", nullable: false),
                    VehicleAtPumpRequired = table.Column<bool>(type: "bit", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2(3)", nullable: true),
                    UpdatedBy = table.Column<int>(type: "int", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FuelEvidenceSettings", x => x.Id);
                    table.CheckConstraint("CK_FuelEvidenceSettings_Single", "[Id] = 1");
                });

            migrationBuilder.InsertData(
                schema: "fleet",
                table: "FuelEvidenceSettings",
                columns: new[] { "Id", "PumpDisplayRequired", "ReceiptRequired", "UpdatedAt", "UpdatedBy", "VehicleAtPumpRequired" },
                values: new object[] { 1, true, true, null, null, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FuelEvidenceSettings",
                schema: "fleet");

            migrationBuilder.DropColumn(
                name: "PumpDisplayRequired",
                schema: "fleet",
                table: "VehicleExpense");

            migrationBuilder.DropColumn(
                name: "ReceiptRequired",
                schema: "fleet",
                table: "VehicleExpense");

            migrationBuilder.DropColumn(
                name: "VehicleAtPumpRequired",
                schema: "fleet",
                table: "VehicleExpense");
        }
    }
}
