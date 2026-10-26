using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Projects.Data.Migrations
{
    /// <summary>
    /// Price cases can be opened on an equipment cost (Fleet: fuel, rental and other costs of a machine on a project).
    /// Only widens the allowed source types: no row is changed.
    /// </summary>
    internal partial class EquipmentCostPriceCases : Migration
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
                sql: "[SourceType] IN ('ProjectExpense', 'SupplierInvoiceLine', 'VehicleExpense', 'OfficeExpense', 'EquipmentCost')");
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
                sql: "[SourceType] IN ('ProjectExpense', 'SupplierInvoiceLine', 'VehicleExpense', 'OfficeExpense')");
        }
    }
}
