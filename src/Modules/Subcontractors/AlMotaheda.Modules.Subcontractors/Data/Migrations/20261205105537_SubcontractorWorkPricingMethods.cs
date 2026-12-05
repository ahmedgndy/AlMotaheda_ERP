using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlMotaheda.Modules.Subcontractors.Data.Migrations
{
    /// <inheritdoc />
    internal partial class SubcontractorWorkPricingMethods : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PricingMethod",
                schema: "sub",
                table: "ContractItem",
                type: "varchar(20)",
                unicode: false,
                maxLength: 20,
                nullable: false,
                defaultValue: "Quantity");

            migrationBuilder.AddColumn<string>(
                name: "RateUnit",
                schema: "sub",
                table: "ContractItem",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_ContractItem_Pricing",
                schema: "sub",
                table: "ContractItem",
                sql: "([PricingMethod] <> 'FixedAmount' OR ([Unit] = 'Lot' AND [Quantity] = 1)) AND (([PricingMethod] = 'Custom' AND [RateUnit] IS NOT NULL) OR ([PricingMethod] <> 'Custom' AND [RateUnit] IS NULL))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ContractItem_PricingMethod",
                schema: "sub",
                table: "ContractItem",
                sql: "[PricingMethod] IN ('Quantity', 'FixedAmount', 'Hourly', 'Daily', 'PerTrip', 'Custom')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ContractItem_Pricing",
                schema: "sub",
                table: "ContractItem");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ContractItem_PricingMethod",
                schema: "sub",
                table: "ContractItem");

            migrationBuilder.DropColumn(
                name: "PricingMethod",
                schema: "sub",
                table: "ContractItem");

            migrationBuilder.DropColumn(
                name: "RateUnit",
                schema: "sub",
                table: "ContractItem");
        }
    }
}
