using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Archive.Data.Migrations
{
    /// <summary>
    /// A document can be linked to a machine's rental agreement (the contract, quotation, invoices, return photos).
    /// Only widens the allowed link types: no row is changed.
    /// </summary>
    internal partial class EquipmentRentalLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_DocumentLink_EntityType",
                schema: "docs",
                table: "DocumentLink");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DocumentLink_EntityType",
                schema: "docs",
                table: "DocumentLink",
                sql: "[EntityType] IN ('Expense', 'SupplierPayment', 'DailyReport', 'ReportRequest', 'LaborSheet', 'SubContract', 'SubPayment', 'Equipment', 'EquipmentCost', 'Budget', 'CustodyEntry', 'SupplyAgreement', 'PayrollSettlement', 'ContractVariation', 'EquipmentRental')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_DocumentLink_EntityType",
                schema: "docs",
                table: "DocumentLink");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DocumentLink_EntityType",
                schema: "docs",
                table: "DocumentLink",
                sql: "[EntityType] IN ('Expense', 'SupplierPayment', 'DailyReport', 'ReportRequest', 'LaborSheet', 'SubContract', 'SubPayment', 'Equipment', 'EquipmentCost', 'Budget', 'CustodyEntry', 'SupplyAgreement', 'PayrollSettlement', 'ContractVariation')");
        }
    }
}
