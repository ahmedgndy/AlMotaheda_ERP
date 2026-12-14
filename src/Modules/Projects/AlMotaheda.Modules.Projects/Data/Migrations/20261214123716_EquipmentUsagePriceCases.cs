using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Projects.Data.Migrations
{
    /// <inheritdoc />
    internal partial class EquipmentUsagePriceCases : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_PriceException_SourceType",
                schema: "projects",
                table: "PriceException");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PriceException_SourceType",
                schema: "projects",
                table: "PriceException",
                sql: "[SourceType] IN ('ProjectExpense', 'SupplierInvoiceLine', 'VehicleExpense', 'OfficeExpense', 'EquipmentCost', 'EquipmentRequest', 'WorkerRate', 'SupplyRequestLine', 'EquipmentUsage')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_PriceException_SourceType",
                schema: "projects",
                table: "PriceException");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PriceException_SourceType",
                schema: "projects",
                table: "PriceException",
                sql: "[SourceType] IN ('ProjectExpense', 'SupplierInvoiceLine', 'VehicleExpense', 'OfficeExpense', 'EquipmentCost', 'EquipmentRequest', 'WorkerRate', 'SupplyRequestLine')");
        }
    }
}
